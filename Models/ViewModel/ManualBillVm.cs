using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace KhanLogistics.Models.ViewModel
{
    public class ExistingBillMatchInfo
    {
        public string Source { get; set; } = string.Empty; // "Imported" or "Manual"
        public int BillID { get; set; }
        public string BillNum { get; set; } = string.Empty;
        public string FactoryName { get; set; } = string.Empty;
        public string? VendorName { get; set; }
        public DateTime? BillDate { get; set; }
        public string BillDateDisplay => BillDate?.ToString("dd-MM-yyyy") ?? "-";
        public decimal Amount { get; set; }
        public string MatchReason { get; set; } = string.Empty;
    }

    public class ManualBillCreateVm
    {
        [Required(ErrorMessage = "Factory / Transporter selection is required")]
        [Display(Name = "Factory")]
        public int FID { get; set; }

        [Required(ErrorMessage = "Vendor / Transporter name is required")]
        [Display(Name = "Vendor / Transporter Name")]
        [StringLength(150)]
        public string VendorName { get; set; } = "KHAN TRANSPORT";

        [Required(ErrorMessage = "Bill Number is required")]
        [Display(Name = "Bill Number")]
        [StringLength(100)]
        public string BillNum { get; set; } = string.Empty;

        [Required(ErrorMessage = "Bill Date is required")]
        [Display(Name = "Bill Date")]
        [DataType(DataType.Date)]
        public DateTime BillDate { get; set; } = DateTime.Today;

        [Required(ErrorMessage = "Bill Type is required")]
        [Display(Name = "Bill Type")]
        [StringLength(500)]
        public string BillDescription { get; set; } = "Supplementary Bill";

        [Required(ErrorMessage = "Taxable Amount is required")]
        [Display(Name = "Taxable Amount")]
        [Range(0.01, 999999999.99, ErrorMessage = "Taxable Amount must be a positive number greater than zero")]
        public decimal TaxableAmount { get; set; }

        [Display(Name = "GST Rate (%)")]
        [Range(0, 100.00, ErrorMessage = "GST Rate must be between 0% and 100%")]
        public decimal GstRate { get; set; } = 18.00m;

        [Display(Name = "GST Amount")]
        public decimal GstAmount { get; set; }

        [Required(ErrorMessage = "Total Bill Amount is required")]
        [Display(Name = "Total Bill Amount (Actual Amount)")]
        public decimal ActualAmount { get; set; }

        [Display(Name = "Factory Deduction")]
        [Range(0, 999999999.99, ErrorMessage = "Deduction must be a non-negative number")]
        public decimal Deduction { get; set; } = 0.00m;

        [Display(Name = "Final Price (Taxable minus Deduction)")]
        public decimal FinalPrice { get; set; }

        [Display(Name = "GST Received Date (Optional)")]
        [DataType(DataType.Date)]
        public DateTime? GstDate { get; set; }

        // Optional Logistics Columns (Independent of Dispatches)
        [Display(Name = "Challan Number (Optional)")]
        [StringLength(100)]
        public string? ChallanNumber { get; set; }

        [Display(Name = "LR Number (Optional)")]
        [StringLength(100)]
        public string? LRNumber { get; set; }

        [Display(Name = "Dispatch Quantity (MT) (Optional)")]
        [Range(0, 999999.999, ErrorMessage = "Quantity must be positive")]
        public decimal? DispatchQuantity { get; set; }

        [Display(Name = "Vehicle Number (Optional)")]
        [StringLength(50)]
        public string? VehicleNumber { get; set; }

        [Display(Name = "Remarks (Optional)")]
        [StringLength(500)]
        public string? Remarks { get; set; }

        [Display(Name = "Supporting Document (Optional)")]
        public IFormFile? SupportingDocument { get; set; }

        // Navigation & Selection Lists
        public List<SelectListItem> FactoryList { get; set; } = new List<SelectListItem>();
        public List<SelectListItem> BillTypeList { get; set; } = new List<SelectListItem>();

        // Duplicate / Ambiguous match review fields
        public bool IsDuplicateBlocked { get; set; }
        public bool IsAmbiguousMatch { get; set; }
        public string? DuplicateWarningMessage { get; set; }
        public List<ExistingBillMatchInfo> PotentialMatches { get; set; } = new List<ExistingBillMatchInfo>();
    }

    public class ManualBillEditVm : ManualBillCreateVm
    {
        [Required]
        public int ManualBillID { get; set; }

        public bool IsActive { get; set; } = true;
    }

    public class ManualBillPaymentItemVm
    {
        public int ManualPaymentID { get; set; }
        public int? PId { get; set; }
        public DateTime PaymentReceivedDate { get; set; }
        public string PaymentReceivedDateDisplay => PaymentReceivedDate.ToString("dd-MM-yyyy");
        public decimal PaymentReceivedAmount { get; set; }
        public string? PaymentReference { get; set; }
        public decimal TDSAmount { get; set; }
        public decimal ShortageDeduction { get; set; }
        public bool IsConfirmed { get; set; }
        public string Source { get; set; } = "ManualEntry";
        public string? Remarks { get; set; }
        public DateTime CreatedDate { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
    }

    public class ManualBillDetailsVm
    {
        public int ManualBillID { get; set; }
        public int FID { get; set; }
        public string FactoryName { get; set; } = string.Empty;
        public string VendorName { get; set; } = string.Empty;
        public string BillNum { get; set; } = string.Empty;
        public DateTime BillDate { get; set; }
        public string BillDateDisplay => BillDate.ToString("dd-MM-yyyy");
        public string BillDescription { get; set; } = string.Empty;

        public decimal TaxableAmount { get; set; }
        public decimal GstRate { get; set; }
        public decimal GstAmount { get; set; }
        public decimal ActualAmount { get; set; }
        public decimal Deduction { get; set; }
        public decimal FinalPrice { get; set; }

        public string? ChallanNumber { get; set; }
        public string? LRNumber { get; set; }
        public decimal? DispatchQuantity { get; set; }
        public string? VehicleNumber { get; set; }
        public string? Remarks { get; set; }
        public bool IsActive { get; set; }

        // Cumulative payment status & accounting settlement
        public decimal TotalReceived { get; set; }
        public decimal TotalTds { get; set; }
        public decimal TotalDeduction { get; set; }

        // Freight / Taxable settlement
        public decimal FreightSettled => Math.Min(TaxableAmount, TotalReceived + TotalTds + TotalDeduction);
        public decimal FreightBalance => Math.Max(0, TaxableAmount - (TotalReceived + TotalTds + TotalDeduction));
        public bool IsFreightSettled => FreightBalance <= 0;

        // Payment overflow above TaxableAmount towards GST
        public decimal PaymentOverflowToGst => Math.Max(0, (TotalReceived + TotalTds + TotalDeduction) - TaxableAmount);

        // GST settlement
        public bool HasGstReceived => GstDate.HasValue;
        public decimal GstSettled => HasGstReceived ? GstAmount : Math.Min(GstAmount, PaymentOverflowToGst);
        public decimal GstPendingAmount => Math.Max(0, GstAmount - GstSettled);

        // Total settlement & genuine outstanding balance
        public decimal TotalSettled => FreightSettled + GstSettled;
        public decimal RemainingBalance => Math.Max(0, ActualAmount - TotalSettled);

        // Status flags
        public bool IsFullyPaid => RemainingBalance <= 0;
        public bool IsFreightPaidGstPending => IsFreightSettled && GstPendingAmount > 0 && !HasGstReceived;

        // Register Page Assignment Status
        public bool IsRegistered { get; set; }
        public string? RegisteredBookName { get; set; }
        public int? RegisteredPageNumber { get; set; }
        public int? RegisteredSerialNumber { get; set; }
        public bool IsLocked { get; set; }

        // GST Received Status
        public DateTime? GstDate { get; set; }
        public string GstDateDisplay => GstDate?.ToString("dd-MM-yyyy") ?? "-";

        // Revision & Supersession Status
        public bool IsSuperseded { get; set; }
        public int? SupersededByManualBillID { get; set; }
        public int? OriginalManualBillID { get; set; }
        public int RevisionNumber { get; set; }
        public DateTime? RevisionDate { get; set; }
        public string RevisionDateDisplay => RevisionDate?.ToString("dd-MM-yyyy") ?? "-";
        public string? RevisionReason { get; set; }
        public string? PdfFilePath { get; set; }
        public List<ManualBillRevisionItemVm> RevisionHistory { get; set; } = new List<ManualBillRevisionItemVm>();

        public List<ManualBillPaymentItemVm> Payments { get; set; } = new List<ManualBillPaymentItemVm>();
    }

    public class ManualBillRevisionItemVm
    {
        public int ManualBillID { get; set; }
        public int RevisionNumber { get; set; }
        public string Status { get; set; } = string.Empty; // "Active (Current)" or "Superseded"
        public DateTime BillDate { get; set; }
        public string BillDateDisplay => BillDate.ToString("dd-MM-yyyy");
        public string BillDescription { get; set; } = string.Empty;
        public decimal TaxableAmount { get; set; }
        public decimal GstRate { get; set; }
        public decimal GstAmount { get; set; }
        public decimal ActualAmount { get; set; }
        public DateTime? RevisionDate { get; set; }
        public string RevisionDateDisplay => RevisionDate?.ToString("dd-MM-yyyy") ?? "-";
        public string? RevisionReason { get; set; }
        public string? ChangedBy { get; set; }
        public string? PdfFilePath { get; set; }
    }

    public class ManualBillReviseVm
    {
        [Required]
        public int OriginalManualBillID { get; set; }

        public int FID { get; set; }
        public string FactoryName { get; set; } = string.Empty;
        public string VendorName { get; set; } = string.Empty;
        public string OriginalBillNum { get; set; } = string.Empty;
        public DateTime OriginalBillDate { get; set; }
        public string OriginalBillDateDisplay => OriginalBillDate.ToString("dd-MM-yyyy");
        public string OriginalBillDescription { get; set; } = string.Empty;
        public decimal OriginalTaxableAmount { get; set; }
        public decimal OriginalGstRate { get; set; }
        public decimal OriginalGstAmount { get; set; }
        public decimal OriginalActualAmount { get; set; }
        public int CurrentRevisionNumber { get; set; }
        public bool IsRegistered { get; set; }
        public string? RegisterReference { get; set; }

        // Revised inputs
        [Required(ErrorMessage = "Revised Bill Date is required")]
        [Display(Name = "Revised Bill Date")]
        [DataType(DataType.Date)]
        public DateTime RevisedBillDate { get; set; } = DateTime.Today;

        [Required(ErrorMessage = "Revised Bill Type is required")]
        [Display(Name = "Revised Bill Type")]
        [StringLength(500)]
        public string RevisedBillDescription { get; set; } = "Reimbursement Toll Bill";

        [Required(ErrorMessage = "Revised Taxable Amount is required")]
        [Display(Name = "Revised Taxable Amount (₹)")]
        [Range(0.01, 999999999.99, ErrorMessage = "Taxable Amount must be a positive number greater than zero")]
        public decimal RevisedTaxableAmount { get; set; }

        [Display(Name = "GST Rate (%)")]
        [Range(0, 100.00, ErrorMessage = "GST Rate must be between 0% and 100%")]
        public decimal RevisedGstRate { get; set; } = 18.00m;

        [Display(Name = "Revised GST Amount (₹)")]
        public decimal RevisedGstAmount { get; set; }

        [Required(ErrorMessage = "Revised Total Bill Amount is required")]
        [Display(Name = "Revised Total Bill Amount (₹)")]
        public decimal RevisedActualAmount { get; set; }

        [Required(ErrorMessage = "Revision reason is required to maintain audit integrity")]
        [Display(Name = "Reason for Revision")]
        [StringLength(500)]
        public string RevisionReason { get; set; } = string.Empty;

        [Display(Name = "Remarks (Optional)")]
        [StringLength(500)]
        public string? Remarks { get; set; }

        [Display(Name = "Upload Revised PDF File (Optional)")]
        public IFormFile? RevisedPdfFile { get; set; }

        public List<SelectListItem> BillTypeList { get; set; } = new List<SelectListItem>();
    }

    public class ManualBillPaymentCreateVm
    {
        [Required]
        public int ManualBillID { get; set; }

        // Header display fields
        public string BillNum { get; set; } = string.Empty;
        public string FactoryName { get; set; } = string.Empty;
        public string VendorName { get; set; } = string.Empty;
        public decimal ActualAmount { get; set; }
        public decimal AlreadyReceived { get; set; }
        public decimal AlreadyTds { get; set; }
        public decimal RemainingBalance { get; set; }
        public decimal GstPending { get; set; }
        public bool IsFreightSettled { get; set; }

        // Payment entry fields
        [Required(ErrorMessage = "Payment received date is required")]
        [Display(Name = "Payment Received Date")]
        [DataType(DataType.Date)]
        public DateTime PaymentReceivedDate { get; set; } = DateTime.Today;

        [Required(ErrorMessage = "Payment received amount is required")]
        [Display(Name = "Payment Received Amount")]
        [Range(0.01, 999999999.99, ErrorMessage = "Received amount must be greater than 0")]
        public decimal PaymentReceivedAmount { get; set; }

        [Display(Name = "UTR / Cheque / Voucher Number (Optional)")]
        [StringLength(100)]
        public string? PaymentReference { get; set; }

        [Display(Name = "TDS Deducted (₹)")]
        [Range(0, 999999999.99, ErrorMessage = "TDS must be non-negative")]
        public decimal TDSAmount { get; set; } = 0.00m;

        [Display(Name = "Shortage / Claim Deduction (₹)")]
        [Range(0, 999999999.99, ErrorMessage = "Shortage deduction must be non-negative")]
        public decimal ShortageDeduction { get; set; } = 0.00m;

        [Display(Name = "Remarks")]
        [StringLength(500)]
        public string? Remarks { get; set; }
    }

    public class PaymentUploadExceptionItem
    {
        public int RowNumber { get; set; }
        public string BillNum { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty; // "Unmatched", "Ambiguous", "DuplicateSkipped", "FormatError"
        public string Details { get; set; } = string.Empty;
        public double Amount { get; set; }
        public string? Reference { get; set; }
    }

    public class PaymentUploadResultVm
    {
        public int TotalRowsScanned { get; set; }
        public int ImportedBillsUpdatedCount { get; set; }
        public int ManualPaymentsAddedCount { get; set; }
        public int DuplicatesSkippedCount { get; set; }
        public int UnmatchedCount { get; set; }
        public int AmbiguousCount { get; set; }

        public List<string> UpdatedBillNumbers { get; set; } = new List<string>();
        public List<string> AddedManualPaymentReferences { get; set; } = new List<string>();
        public List<PaymentUploadExceptionItem> Exceptions { get; set; } = new List<PaymentUploadExceptionItem>();
    }

    public class ManualBillPaymentUploadItem
    {
        public int RowNumber { get; set; }
        public int? ManualBillID { get; set; }
        public string BillNum { get; set; } = string.Empty;
        public string? FactoryName { get; set; }
        public string? BankRefNo { get; set; }
        public DateTime? PaymentDate { get; set; }
        public decimal BillActualAmount { get; set; }
        public decimal ExistingSettledAmount { get; set; }
        public decimal Amount { get; set; }
        public decimal Received { get; set; }
        public decimal Tds { get; set; }
        public decimal Gst { get; set; }
        public decimal Deduction { get; set; }
        public string Status { get; set; } = string.Empty; // "Ready", "WarningCanOverride", "BlockedDuplicate", "Recorded", "SkippedDuplicate", "Unmatched", "Ambiguous", "Error"
        public string Message { get; set; } = string.Empty;
        public int DuplicateSeverity { get; set; } // 0=None, 1=WarningCanOverride, 2=HardBlock
        public string DuplicateCategory { get; set; } = "None";
        public bool CanSelect => DuplicateSeverity < 2 && (Status == "Ready" || Status == "WarningCanOverride");
        public bool DefaultSelected => Status == "Ready";
    }

    public class ManualBillPaymentConfirmVm
    {
        public string BatchToken { get; set; } = string.Empty;
        public List<int> SelectedRowNumbers { get; set; } = new List<int>();
        public List<int> OverrideConfirmedRowNumbers { get; set; } = new List<int>();
        public Dictionary<int, string>? OverrideRemarks { get; set; }
    }

    public class ManualBillPaymentUploadVm
    {
        // Batch File Upload
        [Display(Name = "Upload Payment Excel File (.xlsx, .xls)")]
        public IFormFile? File { get; set; }

        // Preview / Batch State
        public bool IsPreview { get; set; }
        public string? BatchToken { get; set; }
        public string? FileName { get; set; }

        // Processing Results
        public bool IsProcessed { get; set; }
        public int TotalScanned { get; set; }
        public int TotalReady { get; set; }
        public int TotalWarnings { get; set; }
        public int TotalRecorded { get; set; }
        public int TotalSkippedDuplicates { get; set; }
        public int TotalErrors { get; set; }
        public List<ManualBillPaymentUploadItem> ProcessedItems { get; set; } = new List<ManualBillPaymentUploadItem>();
    }

    public class ManualBillGstRecordItem
    {
        public int RowNumber { get; set; }
        public string BillNum { get; set; } = string.Empty;
        public DateTime? GstReceivedDate { get; set; }
        public decimal GstAmountVerified { get; set; }
        public decimal? BillGstAmount { get; set; }
        public string Status { get; set; } = string.Empty; // "Recorded", "AlreadyRecorded", "Unmatched", "Mismatch", "Error"
        public string Message { get; set; } = string.Empty;
    }

    public class ManualBillGstRecordVm
    {
        // Batch File Upload Option
        [Display(Name = "Upload GST Received Excel File (.xlsx, .xls)")]
        public IFormFile? File { get; set; }

        // Single Entry Option
        [Display(Name = "Manual Bill Number")]
        public string? SingleBillNum { get; set; }

        [Display(Name = "GST Received Date")]
        [DataType(DataType.Date)]
        public DateTime? SingleGstReceivedDate { get; set; } = DateTime.Today;

        [Display(Name = "GST Amount for Verification (₹)")]
        public decimal? SingleGstAmount { get; set; }

        [Display(Name = "Remarks")]
        public string? SingleRemarks { get; set; }

        // Processing Results
        public bool IsProcessed { get; set; }
        public int TotalScanned { get; set; }
        public int TotalRecorded { get; set; }
        public int TotalSkipped { get; set; }
        public int TotalMismatches { get; set; }
        public List<ManualBillGstRecordItem> ProcessedItems { get; set; } = new List<ManualBillGstRecordItem>();
    }
}

