using System;using System.Collections.Generic;using System.Web.Mvc;
namespace POS.Models { public class PaymentWiseReportViewModel {
 public string StoreCode {get;set;} public DateTime DateFrom {get;set;}=new DateTime(DateTime.Today.Year,DateTime.Today.Month,1);
 public DateTime DateTo {get;set;}=DateTime.Today; public int PosNo {get;set;} public string ReportType {get;set;}="summary";
 public string PaymentMode {get;set;}="";public bool IsAdmin {get;set;} public List<SelectListItem> Stores {get;set;}=new List<SelectListItem>();
} }
