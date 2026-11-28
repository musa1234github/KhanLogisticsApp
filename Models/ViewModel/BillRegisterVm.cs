using System;
using System.Collections.Generic;
using System.Linq;

namespace KhanLogistics.Models.ViewModel
{
    public class BillRegisterLineItem
    {
        public int BillID { get; set; }
        public int? ManualBillID { get; set; }
        public bool IsManualBill => ManualBillID.HasValue && ManualBillID.Value > 0;
        public string? BillDescription { get; set; }
        public string BillNum { get; set; } = string.Empty;
        public DateTime? BillDate { get; set; }
        public DateTime? EarliestDispatchDate { get; set; }
        public string BillDateDisplay => BillDate?.ToString("dd-MM-yyyy") ?? "";

        // Column 3: LR Count (count of challans attached to bill)
        public int LrCount { get; set; }

        // Column 4: Qty (Total dispatch quantity)
        public double Quantity { get; set; }

        // Dynamic Dispatch Valuation & Factory Deductions
        public double OriginalDispatchValue { get; set; }
        public double FactoryDeduction { get; set; }

        // Column 5: Final Price (Original Dispatch Value minus Actual Factory Deduction)
        public double FinalPrice { get; set; }
        public double TaxableAmount { get => FinalPrice; set => FinalPrice = value; } // Backward-compatible alias

        // Column 6: GST (18% of Final Price)
        public double? Gst { get; set; }

        // Column 7: Final Amount (Final Price + GST)
        public double FinalAmount { get; set; }
        public double ActualAmount { get => FinalAmount; set => FinalAmount = value; } // Backward-compatible alias

        // Payment Confirmation Status (BillTables.PId != null && BillTables.PaymentReceived != null)
        public bool IsPaymentConfirmed { get; set; }

        // Column 8: Payment Received Date (from linked PaymentTable.PayRecDate)
        public DateTime? PaymentReceivedDate { get; set; }
        public string PaymentReceivedDateDisplay => (IsPaymentConfirmed && PaymentReceivedDate.HasValue) 
            ? PaymentReceivedDate.Value.ToString("dd-MM-yyyy") 
            : "";

        // Column 9: Payment Received Amount
        public double? PaymentReceivedAmount { get; set; }

        // Column 10: TDS (Deducted on confirmed payment; 0.00 if zero deduction; blank if unconfirmed)
        public double? Tds { get; set; }

        // Column 11: TDS Confirmation Signature Space (Blank for physical signature)
        public string TdsSignature => "";

        // Column 12: GST Received Date (from BillTables.GstDate; blank until confirmed)
        public DateTime? GstReceivedDate { get; set; }
        public string GstReceivedDateDisplay => GstReceivedDate?.ToString("dd-MM-yyyy") ?? "";

        // Column 13: GST Confirmation Signature Space (Blank for physical signature)
        public string GstSignature => "";

        // Permanent Register Metadata
        public int VolumeNumber { get; set; } = 2;
        public string VolumeShortLabel => VolumeNumber == 1 ? "Vol. 1" : "Vol. 2";
        public int PageNumber { get; set; }
        public int SerialNumber { get; set; }
        public bool IsLocked { get; set; }
        public bool IsLateBill { get; set; }
        public bool SpansMonths { get; set; } = false;
        public string? MultiMonthNote { get; set; } = null;
        public bool IsCrossVolumeSupplementary { get; set; }
        public int? CrossVolumeNumber { get; set; }
        public string? CrossVolumeBookName { get; set; }

        // Dynamic Continuation Entry Metadata (deprecated - Multi-month removed)
        public bool IsContinuationEntry { get; set; } = false;
        public int? PrimaryBookId { get; set; }
        public string? PrimaryBookName { get; set; }
        public int? PrimaryVolumeNumber { get; set; }
        public string? PrimaryMonthName { get; set; }
        public int? PrimaryPageNumber { get; set; }
        public int? PrimarySerialNumber { get; set; }

        public string SerialNumberDisplay => SerialNumber > 0 ? SerialNumber.ToString() : "-";

        public string VolumePageSerialReference => PageNumber > 0 ? $"Page {PageNumber}" : "";

        public string ContinuationReference => "";
    }

    public class BillRegisterPageGroup
    {
        public int RegisterVolume { get; set; } = 2;
        public string VolumeShortLabel => RegisterVolume == 1 ? "VOL. 1 (JAN–JUL 2026)" : "VOL. 2 (AUG 2026+)";
        public int PageNumber { get; set; }
        public bool IsDraftPreview { get; set; }
        public int DraftPageNumber { get; set; }
        public string SerialRangeLabel
        {
            get
            {
                var serials = Items
                    .Where(i => i.SerialNumber > 0)
                    .Select(i => i.SerialNumber)
                    .ToList();
                if (!serials.Any()) return string.Empty;
                int min = serials.Min();
                int max = serials.Max();
                return min == max ? $"S-{min}" : $"S-{min}–{max}";
            }
        }
        public string PageBadgeLabel => IsDraftPreview
            ? $"DRAFT PREVIEW {DraftPageNumber:D2} (UNASSIGNED)"
            : $"PAGE NO: {PageNumber:D2}";
        public string PageTotalLabel => IsDraftPreview
            ? $"DRAFT PREVIEW {DraftPageNumber:D2} TOTAL:"
            : $"PAGE {PageNumber:D2} TOTAL:";
        public List<BillRegisterLineItem> Items { get; set; } = new List<BillRegisterLineItem>();
        public double PageTotalQuantity { get; set; }
        public double PageTotalOriginalValue { get; set; }
        public double PageTotalFactoryDeduction { get; set; }
        public double PageTotalFinalPrice { get; set; }
        public double PageTotalTaxableAmount { get => PageTotalFinalPrice; set => PageTotalFinalPrice = value; }
        public double PageTotalGst { get; set; }
        public double PageTotalFinalAmount { get; set; }
        public double PageTotalActualAmount { get => PageTotalFinalAmount; set => PageTotalFinalAmount = value; }
        public double PageTotalReceivedAmount { get; set; }
        public double PageTotalTds { get; set; }
    }

    public class BillRegisterPrintVm
    {
        public int Month { get; set; }
        public int Year { get; set; }
        public string MonthYearHeading { get; set; } = string.Empty; // e.g. "MAR - 2026"
        public int? FID { get; set; }
        public int? SelectedVolume { get; set; }
        public int ResolvedVolume { get; set; } = 2;
        public string VolumeTitle { get; set; } = string.Empty;
        public string VolumeShortLabel { get; set; } = string.Empty;
        public bool IsCanonicalVolumeForMonth { get; set; } = true;
        public List<string> CrossVolumeNotices { get; set; } = new List<string>();
        public string FactoryName { get; set; } = "ALL FACTORIES";
        public string BookName { get; set; } = string.Empty;
        public bool IsLocked { get; set; }
        public bool RequiresFactorySelection { get; set; }
        public bool IsDraftPreviewRequested { get; set; }
        public bool IsPreAutoAssignCutoffMonth { get; set; }
        public int AutoAssignedCount { get; set; }
        public int LockedBillsCount { get; set; }
        public int UnassignedBillsCount { get; set; }
        public bool HasLockedAssignments => Pages.Any(p => !p.IsDraftPreview);
        public bool HasDraftPreviewPages => Pages.Any(p => p.IsDraftPreview);
        public string StatusText => RequiresFactorySelection
            ? "FACTORY SELECTION REQUIRED"
            : (IsLocked
                ? "LOCKED & FINALIZED"
                : (HasLockedAssignments && UnassignedBillsCount > 0
                    ? $"PARTIAL LOCK ({LockedBillsCount} LOCKED + {UnassignedBillsCount} UNASSIGNED PREVIEW)"
                    : (HasDraftPreviewPages
                        ? $"DRAFT PREVIEW MODE ({UnassignedBillsCount} UNASSIGNED - NOT LOCKED)"
                        : "PREVIEW MODE")));
        public int StartPageNumber { get; set; }
        public int? EndPageNumber { get; set; }
        public int RowsPerPage { get; set; } = 25;
        public List<BillRegisterPageGroup> Pages { get; set; } = new List<BillRegisterPageGroup>();

        // Month Grand Totals
        public int GrandTotalBills { get; set; }
        public double GrandTotalQuantity { get; set; }
        public double GrandTotalOriginalValue { get; set; }
        public double GrandTotalFactoryDeduction { get; set; }
        public double GrandTotalFinalPrice { get; set; }
        public double GrandTotalTaxableAmount { get => GrandTotalFinalPrice; set => GrandTotalFinalPrice = value; }
        public double GrandTotalGst { get; set; }
        public double GrandTotalFinalAmount { get; set; }
        public double GrandTotalActualAmount { get => GrandTotalFinalAmount; set => GrandTotalFinalAmount = value; }
        public double GrandTotalReceivedAmount { get; set; }
        public double GrandTotalTds { get; set; }
    }

    public class BillRegisterMappingVm
    {
        public int SelectedMonth { get; set; }
        public int SelectedYear { get; set; }
        public int? SelectedFID { get; set; }
        public int? SelectedVolume { get; set; }
        public int ResolvedVolume { get; set; } = 2;
        public string VolumeTitle { get; set; } = string.Empty;
        public string VolumeShortLabel { get; set; } = string.Empty;
        public bool IsCanonicalVolumeForMonth { get; set; } = true;
        public List<string> CrossVolumeNotices { get; set; } = new List<string>();
        public bool IsBookLocked { get; set; }
        public int StartPageNumber { get; set; } = 1;
        public int RowsPerPage { get; set; } = 25;
        public int TotalBillsCount { get; set; }
        public int AssignedBillsCount { get; set; }
        public int UnassignedBillsCount { get; set; }
        public int AutoAssignedCount { get; set; }
        public bool IsAutoAssignEligibleMonth { get; set; }
        public bool IsPreAutoAssignCutoffMonth => !IsAutoAssignEligibleMonth;
        public List<BillRegisterLineItem> Items { get; set; } = new List<BillRegisterLineItem>();
        public List<RegisterBookAuditItem> AuditBooks { get; set; } = new List<RegisterBookAuditItem>();

        // Read-only Bill Search & Focused Bill View
        public string? SearchBill { get; set; }
        public string? HighlightBill { get; set; }
        public int? FocusBillId { get; set; }
        public int? FocusManualBillId { get; set; }
        public bool IsFocusedBillView => !string.IsNullOrWhiteSpace(HighlightBill) || FocusBillId.HasValue || FocusManualBillId.HasValue;
        public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SearchBill);
        public List<BillRegisterSearchResultItem> SearchResults { get; set; } = new List<BillRegisterSearchResultItem>();

        // Monthly Grand Totals for displayed/filtered bills
        public double TotalQuantity => Items.Sum(i => i.Quantity);
        public double TotalFinalPrice => Items.Sum(i => i.FinalPrice);
        public double TotalGst => Items.Sum(i => i.Gst ?? 0);
        public double TotalFinalAmount => Items.Sum(i => i.FinalAmount);
        public double TotalReceivedAmount => Items.Where(i => i.IsPaymentConfirmed).Sum(i => i.PaymentReceivedAmount ?? 0);
        public double TotalTds => Items.Where(i => i.IsPaymentConfirmed).Sum(i => i.Tds ?? 0);
        public bool HasConfirmedPayments => Items.Any(i => i.IsPaymentConfirmed);
    }

    public class RegisterBookAuditItem
    {
        public int BookId { get; set; }
        public string BookName { get; set; } = string.Empty;
        public int RegisterVolume { get; set; } = 2;
        public string VolumeShortLabel => RegisterVolume == 1 ? "VOL. 1 (JAN–JUL 2026)" : "VOL. 2 (AUG 2026+)";
        public int? FID { get; set; }
        public string FactoryName { get; set; } = string.Empty;
        public int DispatchYear { get; set; }
        public int DispatchMonth { get; set; }
        public string MonthName => System.Globalization.DateTimeFormatInfo.CurrentInfo.GetAbbreviatedMonthName(DispatchMonth).ToUpper();
        public int StartPageNumber { get; set; }
        public int? EndPageNumber { get; set; }
        public int TotalPages => EndPageNumber.HasValue && EndPageNumber.Value >= StartPageNumber 
            ? (EndPageNumber.Value - StartPageNumber + 1) 
            : 0;
        public int RowsPerPage { get; set; }
        public bool IsLocked { get; set; }
        public DateTime? LockedDate { get; set; }
        public string? LockedBy { get; set; }
        public int TotalBillsAssigned { get; set; }
    }

    public class BillRegisterSearchResultItem
    {
        public int? BillID { get; set; }
        public int? ManualBillID { get; set; }
        public bool IsManualBill => ManualBillID.HasValue && ManualBillID.Value > 0;
        public string BillNum { get; set; } = string.Empty;
        public DateTime? BillDate { get; set; }
        public string BillDateDisplay => BillDate?.ToString("dd-MM-yyyy") ?? "-";
        public DateTime? DispatchDate { get; set; }
        public string DispatchDateDisplay => DispatchDate?.ToString("dd-MM-yyyy") ?? "-";
        public int? DispatchMonth { get; set; }
        public int? DispatchYear { get; set; }
        public string DispatchMonthYearDisplay => (DispatchMonth is >= 1 and <= 12 && DispatchYear.HasValue)
            ? $"{System.Globalization.DateTimeFormatInfo.CurrentInfo.GetAbbreviatedMonthName(DispatchMonth.Value)} {DispatchYear.Value}"
            : "-";
        public int? FID { get; set; }
        public string FactoryName { get; set; } = "-";
        public int? RegisterVolume { get; set; }
        public string VolumeLabel => RegisterVolume switch
        {
            1 => "Vol. 1 (Jan–Jul 2026)",
            2 => "Vol. 2 (Aug 2026+)",
            _ => "Pre-2026 / N/A"
        };
        public int PageNumber { get; set; }
        public int SerialNumber { get; set; }
        public string SerialNumberDisplay => SerialNumber > 0 ? SerialNumber.ToString() : "-";
        public string AssignmentStatus { get; set; } = "Unassigned";
        public bool IsLocked { get; set; }
        public bool IsLateBill { get; set; }
        public string? BookName { get; set; }
        public bool DiffersFromSelectedMonth { get; set; }
    }
}

