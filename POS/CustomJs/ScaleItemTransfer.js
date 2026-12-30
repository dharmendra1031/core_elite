/* Existing Item Creation page, jQuery and Bootstrap 4. No browser-side device access. */
(function ($) {
    "use strict";
    $(function () {
        var modal = $("#scaleTransferModal");
        if (!modal.length) return;
        var ip = $("#scaleTransferIp"), status = $("#scaleTransferStatus");
        var send = $("#btnScaleTransferStart"), open = $("#btnSendItemsToScale");
        var arabic = modal.attr("data-arabic") === "true";
        var jobId = null, busy = false, timer = null, pollFailures = 0;

        function tr(en, ar) { return arabic ? ar : en; }
        function requestId() {
            var bytes = new Uint8Array(16);
            if (window.crypto && window.crypto.getRandomValues) window.crypto.getRandomValues(bytes);
            else for (var i = 0; i < bytes.length; i++) bytes[i] = Math.floor(Math.random() * 256);
            return Array.prototype.map.call(bytes, function (b) { return ("0" + b.toString(16)).slice(-2); }).join("");
        }
        function token() { return $("#Itemform input[name='__RequestVerificationToken']").val(); }
        function post(url, data) {
            data.__RequestVerificationToken = token();
            return $.ajax({ url: url, method: "POST", data: data, dataType: "json", cache: false, timeout: 60000 });
        }
        function setBusy(value) {
            busy = value;
            send.prop("disabled", value);
            ip.prop("disabled", value);
        }
        function show(message, tone) {
            status.removeClass("d-none alert-info alert-success alert-warning alert-danger")
                .addClass("alert-" + tone).text(message);
        }
        function render(j) {
            jobId = j.jobId;
            ip.val(j.ip);
            var text = j.ip + " | " + tr("Acknowledged", "تم تأكيد") + ": " + j.sent + "/" + j.total
                + "\n" + tr("4 digits", "٤ أرقام") + ": " + j.fourDigits
                + " | " + tr("5 digits", "٥ أرقام") + ": " + j.fiveDigits;
            if (j.uncertain > 0) text += "\n" + tr("Unconfirmed items in current/failed packet", "عناصر غير مؤكدة في الحزمة") + ": " + j.uncertain;
            if (j.shortenedNames > 0) text += "\n" + tr("Names shortened to 36 characters", "أسماء تم اختصارها إلى ٣٦ حرفاً") + ": " + j.shortenedNames;
            if (j.message) text += "\n" + j.message;
            show(text, j.state === "completed" ? "success" : j.state === "running" ? "info" : j.state === "warning" ? "warning" : "danger");
            setBusy(j.state === "running");
        }
        function schedule() {
            window.clearTimeout(timer);
            timer = window.setTimeout(poll, 1200);
        }
        function poll() {
            post(modal.attr("data-status-url"), { jobId: jobId || "" })
                .done(function (response) {
                    pollFailures = 0;
                    if (!response || response.success !== true || !response.job) {
                        setBusy(false);
                        show(tr("Transfer status unavailable. Verify the scale before retrying.", "الحالة غير متاحة. تحقق من الميزان قبل إعادة المحاولة."), "warning");
                        return;
                    }
                    render(response.job);
                    if (busy) schedule();
                })
                .fail(function (xhr) {
                    pollFailures++;
                    if (xhr.status === 403 || pollFailures >= 5) {
                        setBusy(false);
                        show(tr("Could not read status. The transfer may still be running. Check the scale; reopen this dialog to recover status.",
                            "تعذر قراءة الحالة. قد يكون النقل مستمراً. تحقق من الميزان وأعد فتح النافذة."), "warning");
                    } else {
                        show(tr("Reconnecting to transfer status...", "جارٍ استعادة حالة النقل..."), "warning");
                        schedule();
                    }
                });
        }
        open.on("click", function () {
            if (typeof setSelectionMode === "function") setSelectionMode(false);
            modal.modal("show");
            if (busy) return;
            // Recover a running job after refresh or a lost response (same session).
            post(modal.attr("data-status-url"), { jobId: "" }).done(function (r) {
                if (!busy && r && r.success && r.job && r.job.state === "running") {
                    render(r.job);
                    schedule();
                }
            });
        });
        modal.on("shown.bs.modal", function () { if (!busy) ip.focus().select(); });
        ip.on("keydown", function (e) {
            e.stopPropagation();
            if (e.key === "Enter" || e.keyCode === 13) { e.preventDefault(); if (!busy) send.trigger("click"); }
        });
        send.on("click", function () {
            if (busy) return;
            var address = $.trim(ip.val() || "");
            if (!/^\d{1,3}(\.\d{1,3}){3}$/.test(address) ||
                address.split(".").some(function (part) { return Number(part) > 255 || String(Number(part)) !== part; })) {
                show(tr("Enter a valid scale IPv4 address.", "أدخل عنوان IPv4 صحيحاً للميزان."), "warning");
                ip.focus();
                return;
            }
            if (!window.confirm(tr("Send all saved 4- and 5-digit packing barcodes for the login store to " + address + "? Existing PLUs with matching codes may be updated. Unsaved changes are not included.",
                "إرسال جميع الباركودات المحفوظة من ٤ و٥ أرقام للمخزن الحالي إلى " + address + "؟ قد يتم تحديث الرموز المطابقة. التعديلات غير المحفوظة غير مشمولة."))) return;
            setBusy(true);
            jobId = requestId();
            pollFailures = 0;
            show(tr("Preparing saved items...", "جارٍ تجهيز الأصناف المحفوظة..."), "info");
            post(modal.attr("data-start-url"), { scaleIp: address, requestId: jobId })
                .done(function (r) {
                    if (!r || r.success !== true || !r.job) {
                        show(r && r.message ? r.message : tr("Unable to start transfer.", "تعذر بدء النقل."), "danger");
                        setBusy(false);
                        return;
                    }
                    render(r.job);
                    if (busy) schedule();
                })
                .fail(function () {
                    show(tr("Start response was lost. Checking whether a transfer is running...", "فُقد رد بدء النقل. جارٍ التحقق من حالة النقل..."), "warning");
                    schedule();
                });
        });
    });
}(jQuery));
