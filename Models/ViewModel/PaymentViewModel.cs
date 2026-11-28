using Microsoft.AspNetCore.Mvc.Rendering;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace KhanLogistics.Models.ViewModel
{
    public class PaymentViewModel
    {
        public int BillId { get; set; }
        public string? BillNum { get; set; }
        public int FID { get; set; }
        public string FactoryName { get; set; } = string.Empty;
        public IEnumerable<SelectListItem>? FactoryList { get; set; }
        [DisplayFormat(DataFormatString = "{0:dd/MM/yy}", ApplyFormatInEditMode = true)]
        public DateTime? BillDate { get; set; }
        public string? BillType { get; set; }
        public double? PaymentReceived { get; set; }
        public double? Shortage { get; set; }
        public string? DocNumber { get; set; }
        public double? ActualAmount { get; set; }
        public double? Tds { get; set; }
        public double? Gst { get; set; }
    }

    public class RegularPaymentPreviewItem
    {
        public int RowNumber { get; set; }
        public int? BillId { get; set; }
        public string BillNum { get; set; } = string.Empty;
        public string FactoryName { get; set; } = "-";
        public string? DocNumber { get; set; }
        public DateTime? PayRecDate { get; set; }
        public double ActualAmount { get; set; }
        public double PaymentReceived { get; set; }
        public double Tds { get; set; }
        public double Gst { get; set; }
        public double Shortage { get; set; }
        public double EarlyBankFeeDiscount { get; set; }
        public double? ExistingPaymentReceived { get; set; }
        public string? ExistingDocNumber { get; set; }
        public double? ExistingShortage { get; set; }
        public double? ExistingEarlyBankFeeDiscount { get; set; }
        public string Status { get; set; } = string.Empty; // Ready, OverwriteWarning, SkippedDuplicate, Ambiguous, Unmatched, Recorded, Error
        public string Message { get; set; } = string.Empty;
        public bool CanSelect => Status == "Ready" || Status == "OverwriteWarning";
        public bool DefaultSelected => Status == "Ready";
    }

    public class RegularPaymentConfirmVm
    {
        public string BatchToken { get; set; } = string.Empty;
        public List<int> SelectedRowNumbers { get; set; } = new List<int>();
        public List<int> OverwriteConfirmedRowNumbers { get; set; } = new List<int>();
    }

    public class PaymentVm
    {
        public IEnumerable<PaymentViewModel> payments { get; set; } = new List<PaymentViewModel>();
        public IEnumerable<SelectListItem> FactoryList { get; set; } = new List<SelectListItem>();
        public List<int> SelectedIds { get; set; } = new List<int>();

        public int? SelectedFID { get; set; }
        public bool IsPreview { get; set; }
        public bool IsProcessed { get; set; }
        public string? BatchToken { get; set; }
        public string? FileName { get; set; }
        public int TotalScanned { get; set; }
        public int TotalReady { get; set; }
        public int TotalWarnings { get; set; }
        public int TotalRecorded { get; set; }
        public int TotalSkipped { get; set; }
        public int TotalErrors { get; set; }
        public List<RegularPaymentPreviewItem> PreviewItems { get; set; } = new List<RegularPaymentPreviewItem>();
    }
}
