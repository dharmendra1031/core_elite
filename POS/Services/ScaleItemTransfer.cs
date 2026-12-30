using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Hosting;
using Newtonsoft.Json;
using POS.Models;

namespace POS.Services
{
    // No dependency on the Windows Forms executable.
    internal sealed class ScaleItemTransfer
    {
        internal sealed class Validation : Exception
        {
            internal Validation(string message) : base(message) { }
        }

        public sealed class ItemRow
        {
            public string Barcode { get; set; }
            public string NameEn { get; set; }
            public string NameAr { get; set; }
            public decimal? BasePrice { get; set; }
            public decimal? EffectivePrice { get; set; }
        }

        internal sealed class Profile
        {
            public string Ip, SdkRoot, PriceMode, NameLanguage;
            public int DecimalDigits, BarcodeType4, BarcodeType5, Department, WeightUnit;
        }

        internal static List<ItemRow> ReadItems(POSDBMEntities db, string store)
        {
            // Same store availability and effective price as the existing Touch POS.
            // Never use Item Code (POS_ITEM.BarCode) as the packing barcode.
            return db.Database.SqlQuery<ItemRow>(@"
SELECT LTRIM(RTRIM(P.BarCode)) AS Barcode,
       I.Product_NameEng AS NameEn, I.Product_NameArb AS NameAr,
       P.SaleLast AS BasePrice,
       COALESCE(SP.SalePriceOverride, SP.SaleLast, P.SaleLast) AS EffectivePrice
FROM dbo.POS_ItemPacking P
JOIN dbo.POS_ITEM I ON I.Product_No=P.Product_No
" + StorePackingSql.Join + @"
WHERE LEN(LTRIM(RTRIM(P.BarCode))) IN (4,5)
  AND " + StorePackingSql.Available + @"
ORDER BY P.BarCode, P.Id, I.id;",
                StorePackingSql.StoreParameter(store)).ToList();
        }

        private static string Setting(string name)
        {
            return (ConfigurationManager.AppSettings["ScaleTransfer." + name] ?? "").Trim();
        }

        private static int SettingInt(string name, int min, int max)
        {
            int value;
            if (!int.TryParse(Setting(name), NumberStyles.None, CultureInfo.InvariantCulture, out value)
                || value < min || value > max)
                throw new Validation("Configure ScaleTransfer." + name + " before transferring.");
            return value;
        }

        private static bool TryIpv4(string text, out string canonical)
        {
            canonical = null;
            IPAddress parsed;
            // Require canonical dotted-decimal form, not DNS, hex, URL or IPv6.
            if (string.IsNullOrWhiteSpace(text) || !IPAddress.TryParse(text.Trim(), out parsed)
                || parsed.AddressFamily != AddressFamily.InterNetwork || parsed.ToString() != text.Trim())
                return false;
            byte[] b = parsed.GetAddressBytes();
            if (b[0] == 0 || b[0] == 127 || b[0] >= 224 || (b[0] == 169 && b[1] == 254))
                return false;
            canonical = parsed.ToString();
            return true;
        }

        internal static Profile GetProfile(string store, string ip, string sdkRoot)
        {
            if (!string.Equals(Setting("Enabled"), "true", StringComparison.OrdinalIgnoreCase))
                throw new Validation("Scale transfer is disabled. Ask the administrator to configure the scale.");
            string address;
            if (!TryIpv4(ip, out address))
                throw new Validation("Enter a valid IPv4 address (for example 192.168.1.87).");
            //var allowed = Setting("AllowedIps." + store).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            //if (!allowed.Any(x => string.Equals(x.Trim(), address, StringComparison.Ordinal)))
            //    throw new Validation("This scale IP is not approved for your login store.");

            var p = new Profile {
                Ip = address, SdkRoot = sdkRoot,
                DecimalDigits = SettingInt("DecimalDigits", 2, 3),
                BarcodeType4 = SettingInt("BarcodeType4", 0, 99),
                BarcodeType5 = SettingInt("BarcodeType5", 0, 99),
                Department = SettingInt("Department", 0, 99),
                WeightUnit = SettingInt("WeightUnit", 0, 12),
                PriceMode = Setting("PriceMode"),
                NameLanguage = Setting("NameLanguage")
            };
            if (p.PriceMode != "Both" && p.PriceMode != "TouchPOS" && p.PriceMode != "ManagedPOS")
                throw new Validation("Configure ScaleTransfer.PriceMode as Both, TouchPOS or ManagedPOS.");
            if (p.NameLanguage != "EN" && p.NameLanguage != "AR")
                throw new Validation("Configure ScaleTransfer.NameLanguage as EN or AR.");
            if (string.IsNullOrEmpty(sdkRoot))
                throw new Validation("Scale SDK path is missing.");
            string cfg = Path.Combine(sdkRoot, "SYSTEM.CFG");
            string dll = Path.Combine(sdkRoot, Environment.Is64BitProcess ? "x64" : "x86", "rtslabelscale.dll");
            if (!File.Exists(cfg) || !File.Exists(dll))
                throw new Validation("Scale SDK files are missing from App_Data/ScaleSdk.");
            if (!File.ReadAllLines(cfg).Any(line => line.Trim() == "DecimalDigits=" + p.DecimalDigits.ToString(CultureInfo.InvariantCulture)))
                throw new Validation("SYSTEM.CFG DecimalDigits must match the ScaleTransfer setting.");
            return p;
        }

        internal sealed class Prepared
        {
            public readonly List<string> Packets = new List<string>();
            public readonly List<int> PacketSizes = new List<int>();
            public int Total, FourDigits, FiveDigits, ShortenedNames;
        }

        internal static Prepared Prepare(List<ItemRow> rows, Profile profile)
        {
            if (rows.Count == 0)
                throw new Validation("No saved 4- or 5-digit packing barcodes were found for this store.");
            var result = new Prepared();
            var errors = new List<string>();
            var usedPlu = new HashSet<int>();
            var packet = new List<object>();
            foreach (var row in rows)
            {
                string barcode = (row.Barcode ?? "").Trim();
                int plu;
                if ((barcode.Length != 4 && barcode.Length != 5) ||
                    barcode.Any(c => c < '0' || c > '9') ||
                    !int.TryParse(barcode, NumberStyles.None, CultureInfo.InvariantCulture, out plu) || plu == 0)
                {
                    errors.Add(barcode + ": invalid numeric PLU");
                    continue;
                }
                // e.g. 1234 and 01234 both become numeric LFCode 1234.
                // Never overwrite one packing with another silently.
                if (!usedPlu.Add(plu))
                {
                    errors.Add(barcode + ": duplicate numeric PLU");
                    continue;
                }

                decimal? price = profile.PriceMode == "ManagedPOS" ? row.BasePrice : row.EffectivePrice;
                if (profile.PriceMode == "Both" && row.BasePrice != row.EffectivePrice)
                {
                    errors.Add(barcode + ": base and effective store prices differ; choose the correct POS price mode");
                    continue;
                }
                decimal multiplier = profile.DecimalDigits == 3 ? 1000m : 100m;
                decimal scaled = price.GetValueOrDefault() * multiplier;
                if (!price.HasValue || price.Value <= 0 || scaled > 9999999m || decimal.Truncate(scaled) != scaled)
                {
                    errors.Add(barcode + ": missing, invalid or unrepresentable sale price");
                    continue;
                }

                string name = (profile.NameLanguage == "AR" ? row.NameAr : row.NameEn) ?? "";
                if (string.IsNullOrWhiteSpace(name))
                    name = (profile.NameLanguage == "AR" ? row.NameEn : row.NameAr) ?? "";
                name = name.Trim();
                if (name.Length == 0 || name.Any(char.IsControl))
                {
                    errors.Add(barcode + ": invalid item name");
                    continue;
                }
                // The supplied SDK describes a 36-character name field.
                if (name.Length > 36)
                {
                    int length = char.IsHighSurrogate(name[35]) ? 35 : 36;
                    name = name.Substring(0, length);
                    result.ShortenedNames++;
                }

                packet.Add(new {
                    PluName = name,
                    LFCode = plu,
                    Code = barcode, // Preserve leading zeros.
                    BarCode = barcode.Length == 4 ? profile.BarcodeType4 : profile.BarcodeType5, // SDK barcode format ID, NOT actual barcode.
                    UnitPrice = (int)scaled,
                    WeightUnit = profile.WeightUnit,
                    Deptment = profile.Department,
                    Tare = 0, ShlefTime = 0, PackageType = 0, PackageWeight = 0,
                    Tolerance = 0, Message1 = 0, Message2 = 0, LabelId = 0,
                    Rebate = 0, Account = 0, QtyUnit = 0, HotKey = 0, Qrcode = ""
                });
                result.Total++;
                if (barcode.Length == 4) result.FourDigits++; else result.FiveDigits++;
                if (packet.Count == 4) AddPacket(result, packet);
            }
            if (errors.Count > 0)
                throw new Validation("Nothing sent. Correct " + errors.Count + " invalid/conflicting packing row(s): "
                    + string.Join("; ", errors.Take(8)) + (errors.Count > 8 ? "; ..." : ""));
            if (packet.Count > 0) AddPacket(result, packet);
            return result;
        }

        private static void AddPacket(Prepared result, List<object> packet)
        {
            // ANSI native signature: keep transport JSON ASCII-safe (including Arabic names).
            result.Packets.Add(JsonConvert.SerializeObject(packet, Formatting.None,
                new JsonSerializerSettings { StringEscapeHandling = StringEscapeHandling.EscapeNonAscii }));
            result.PacketSizes.Add(packet.Count);
            packet.Clear();
        }

        // One transfer at a time for the entire IIS worker: the SDK has global config.
        // Keep latest job for polling, never access Session, controller or DbContext from worker.
        private static readonly object Gate = new object();
        private static Job latest;
        private static readonly List<Job> Recent = new List<Job>();
        private sealed class Job
        {
            public string Id, Owner, Ip, Message, State;
            public int Total, Sent, FourDigits, FiveDigits, ShortenedNames, Uncertain;
        }

        internal static object Start(string owner, string requestId, Profile profile, Prepared data)
        {
            lock (Gate)
            {
                var previous = Recent.LastOrDefault(x => x.Owner == owner && x.Id == requestId);
                if (previous != null) return Snapshot(previous);
                if (latest != null && latest.State == "running")
                {
                    if (latest.Owner == owner) return Snapshot(latest);
                    throw new Validation("Another scale transfer is currently running. Please wait.");
                }
                var job = new Job {
                    Id = requestId, Owner = owner, Ip = profile.Ip,
                    State = "running", Message = "Connecting to scale...", Total = data.Total,
                    FourDigits = data.FourDigits, FiveDigits = data.FiveDigits, ShortenedNames = data.ShortenedNames
                };
                latest = job;
                Recent.Add(job);
                if (Recent.Count > 30) Recent.RemoveAt(0);
                try
                {
                    HostingEnvironment.QueueBackgroundWorkItem(token => Run(job, profile, data, token));
                }
                catch
                {
                    latest = null;
                    Recent.Remove(job);
                    throw;
                }
                return Snapshot(job);
            }
        }

        internal static object Status(string owner, string jobId)
        {
            lock (Gate)
            {
                var job = Recent.LastOrDefault(x => x.Owner == owner &&
                    (string.IsNullOrEmpty(jobId) || x.Id == jobId));
                return job == null ? null : Snapshot(job);
            }
        }

        private static object Snapshot(Job j)
        {
            return new { jobId = j.Id, ip = j.Ip, state = j.State, message = j.Message,
                total = j.Total, sent = j.Sent, uncertain = j.Uncertain,
                fourDigits = j.FourDigits, fiveDigits = j.FiveDigits, shortenedNames = j.ShortenedNames };
        }

        private static void Run(Job job, Profile profile, Prepared data, CancellationToken token)
        {
            int connId = 0;
            bool connected = false;
            Native native = null;
            string state = "failed", message = "Scale transfer failed.";
            try
            {
                token.ThrowIfCancellationRequested();
                native = Native.Get(profile.SdkRoot);
                int init = native.LoadIni(Path.Combine(profile.SdkRoot, "SYSTEM.CFG"));
                if (init < 0) throw new Validation("SDK configuration load failed (code " + init + ").");
                token.ThrowIfCancellationRequested();
                int rc = native.Connect(profile.Ip, 0, ref connId);
                if (rc < 0) throw new Validation("Unable to connect to scale " + profile.Ip + " (SDK code " + rc + ").");
                connected = true;

                for (int i = 0; i < data.Packets.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    lock (Gate) {
                        job.Message = "Sending packet " + (i + 1) + " of " + data.Packets.Count + "...";
                        job.Uncertain = data.PacketSizes[i]; // If SDK fails, that packet is unconfirmed.
                    }
                    int result = native.Download(connId, data.Packets[i], i);
                    if (result != 0)
                        throw new Validation("SDK rejected packet " + (i + 1) + " (code " + result
                            + "). Its items may be partially written. Remaining packets were not attempted.");
                    lock (Gate) {
                        job.Sent += data.PacketSizes[i];
                        job.Uncertain = 0;
                    }
                }
                state = "completed";
                message = "All packets acknowledged by the scale SDK. Verify labels on the physical scale.";
            }
            catch (OperationCanceledException) { message = "Transfer stopped during application shutdown. Verify scale before retrying."; }
            catch (Validation ex) { message = ex.Message; }
            catch (Exception ex)
            {
                Trace.TraceError("Scale transfer {0}: {1}", job.Id, ex);
                message = "Scale SDK or server error. Check server logs, DLL architecture and network connection.";
            }
            finally
            {
                if (connected)
                {
                    try {
                        int rc = native.Disconnect(connId);
                        if (rc != 0) {
                            state = "warning";
                            message += " Disconnect returned SDK code " + rc + ".";
                        }
                    }
                    catch (Exception ex) {
                        state = "warning";
                        message += " Disconnect failed; verify scale connection.";
                        Trace.TraceError("Scale disconnect {0}: {1}", job.Id, ex);
                    }
                }
                lock (Gate) {
                    job.State = state;
                    job.Message = message;
                }
                Trace.TraceInformation("Scale transfer {0} to {1}: {2}; sent={3}/{4}, uncertain={5}",
                    job.Id, job.Ip, state, job.Sent, job.Total, job.Uncertain);
            }
        }

        // Resolve only the explicitly packaged native DLL, without changing process PATH
        // or placing a non-managed DLL in the ASP.NET bin directory.
        private sealed class Native
        {
            [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
            public delegate int LoadIniDelegate([MarshalAs(UnmanagedType.LPStr)] string cfg);
            [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
            public delegate int ConnectDelegate([MarshalAs(UnmanagedType.LPStr)] string ip, int baud, ref int conn);
            [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
            public delegate int DownloadDelegate(int conn, [MarshalAs(UnmanagedType.LPStr)] string json, int packet);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            public delegate int DisconnectDelegate(int conn);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
            private static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);
            [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true, ExactSpelling = true)]
            private static extern IntPtr GetProcAddress(IntPtr module, string name);
            [DllImport("kernel32.dll")]
            private static extern bool FreeLibrary(IntPtr module);

            public LoadIniDelegate LoadIni;
            public ConnectDelegate Connect;
            public DownloadDelegate Download;
            public DisconnectDelegate Disconnect;

            private static Native instance;
            public static Native Get(string root)
            {
                if (instance != null) return instance; // Only called by the single active worker.
                string path = Path.GetFullPath(Path.Combine(root,
                    Environment.Is64BitProcess ? "x64" : "x86", "rtslabelscale.dll"));
                // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32
                IntPtr h = LoadLibraryExW(path, IntPtr.Zero, 0x00000100 | 0x00000800);
                if (h == IntPtr.Zero)
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    instance = new Native {
                        LoadIni = Export<LoadIniDelegate>(h, "rtscaleLoadIniFile"),
                        Connect = Export<ConnectDelegate>(h, "rtscaleConnect"),
                        Download = Export<DownloadDelegate>(h, "rtscaleDownLoadPLU"),
                        Disconnect = Export<DisconnectDelegate>(h, "rtscaleDisConnect")
                    };
                    // Keep the SDK loaded for the lifetime of the worker process.
                    return instance;
                }
                catch { FreeLibrary(h); throw; }
            }
            private static T Export<T>(IntPtr module, string name) where T : class
            {
                IntPtr p = GetProcAddress(module, name);
                if (p == IntPtr.Zero) throw new EntryPointNotFoundException(name);
                return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
            }
        }
    }
}
