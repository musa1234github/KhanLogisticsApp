using System;
using System.Collections.Generic;

namespace KhanLogistics.Models.ViewModel
{
    public class PaymentRegisterLineItem
    {
        public int BillID { get; set; }
        public int? ManualBillID { get; set; }
        public bool IsManualBill => ManualBillID.HasValue && ManualBillID.Value > 0;

        // Column 1: BILL
        public string BillNum { get; set; } = string.Empty;

        // Column 2: PAGE (Automatically retrieved from TblBillRegister via BillID, including Volume, Page & Serial)
        public string PageNumber { get; set; } = "Pending";
        public int? VolumeNumber { get; set; }
        public int? PhysicalPageNumber { get; set; }
        public int? SerialNumber { get; set; }

        // Column 3: AMOUNT (Actual Bill Amount)
        public double Amount { get; set; }

        // Column 4: RECEIVED (Payment Received)
        public double Received { get; set; }

        // Column 5: TDS
        public double Tds { get; set; }

        // Column 6: GST
        public double Gst { get; set; }

        // Column 7: DEDUCTION (Shortage)
        public double Deduction { get; set; }

        public string? FactoryName { get; set; }
        public DateTime? PaymentDate { get; set; }
        public string PaymentDateDisplay => PaymentDate?.ToString("dd-MM-yyyy") ?? "";
    }

    public class PaymentRegisterVm
    {
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public int? FID { get; set; }
        public int? SelectedVolume { get; set; }
        public string VolumeFilterLabel => SelectedVolume switch
        {
            1 => "Vol. 1: Pre-Aug 2026 (Jan–Jul 2026)",
            2 => "Vol. 2: Main Register (Aug 2026 Onward)",
            _ => "All Register Volumes"
        };
        public string FactoryName { get; set; } = "ALL FACTORIES";

        public List<PaymentRegisterLineItem> Items { get; set; } = new List<PaymentRegisterLineItem>();

        // Table Totals
        public double TotalAmount { get; set; }
        public double TotalReceived { get; set; }
        public double TotalTds { get; set; }
        public double TotalGst { get; set; }
        public double TotalDeduction { get; set; }

        // Bottom Summary Metrics (Strictly preserving Reference Image 2 formulas)
        // AFTER TDS = Total Amount - Total TDS
        public double AfterTds => TotalAmount - TotalTds;

        // AFTER GST = Total Amount - Total TDS - Total GST
        public double AfterGst => TotalAmount - TotalTds - TotalGst;

        // AFTER DED = Total Amount - Total TDS - Total GST - Total Deduction
        public double AfterDed => TotalAmount - TotalTds - TotalGst - TotalDeduction;
    }

    public class PaymentAdviceSummaryItem
    {
        public int PId { get; set; }
        public string AdviceReference { get; set; } = string.Empty; // DocNumber
        public DateTime? PaymentDate { get; set; }
        public string PaymentDateDisplay => PaymentDate?.ToString("dd-MM-yyyy") ?? "";
        public int? FID { get; set; }
        public string FactoryName { get; set; } = string.Empty;
        public string PhysicalPages { get; set; } = "Pending";
        public int TotalBills { get; set; }

        public double TotalAmount { get; set; }
        public double TotalReceived { get; set; }
        public double TotalTds { get; set; }
        public double TotalGst { get; set; }
        public double TotalDeduction { get; set; }
        public double TotalEarlyBankFeeDiscount { get; set; }

        public double AfterTds => TotalAmount - TotalTds;
        public double AfterGst => TotalAmount - TotalTds - TotalGst;
        public double AfterDed => TotalAmount - TotalTds - TotalGst - TotalDeduction;
    }

    public class PaymentAdviceDetailVm
    {
        public int PId { get; set; }
        public string AdviceReference { get; set; } = string.Empty;
        public DateTime? PaymentDate { get; set; }
        public string PaymentDateDisplay => PaymentDate?.ToString("dd-MM-yyyy") ?? "";
        public int? FID { get; set; }
        public string FactoryName { get; set; } = string.Empty;
        public string PhysicalPages { get; set; } = "Pending";

        public List<PaymentRegisterLineItem> Items { get; set; } = new List<PaymentRegisterLineItem>();

        public double TotalAmount { get; set; }
        public double TotalReceived { get; set; }
        public double TotalTds { get; set; }
        public double TotalGst { get; set; }
        public double TotalDeduction { get; set; }
        public double TotalEarlyBankFeeDiscount { get; set; }

        public double AfterTds => TotalAmount - TotalTds;
        public double AfterGst => TotalAmount - TotalTds - TotalGst;
        public double AfterDed => TotalAmount - TotalTds - TotalGst - TotalDeduction;
    }

    public class PaymentAdviceListVm
    {
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public int? FID { get; set; }
        public int? SelectedVolume { get; set; }
        public string VolumeFilterLabel => SelectedVolume switch
        {
            1 => "Vol. 1: Pre-Aug 2026 (Jan–Jul 2026)",
            2 => "Vol. 2: Main Register (Aug 2026 Onward)",
            _ => "All Register Volumes"
        };
        public string FactoryName { get; set; } = "ALL FACTORIES";

        public List<PaymentAdviceSummaryItem> Advices { get; set; } = new List<PaymentAdviceSummaryItem>();

        public int GrandTotalBills => Advices.Sum(a => a.TotalBills);
        public double GrandTotalAmount => Advices.Sum(a => a.TotalAmount);
        public double GrandTotalReceived => Advices.Sum(a => a.TotalReceived);
        public double GrandTotalTds => Advices.Sum(a => a.TotalTds);
        public double GrandTotalGst => Advices.Sum(a => a.TotalGst);
        public double GrandTotalDeduction => Advices.Sum(a => a.TotalDeduction);
        public double GrandTotalAfterDed => Advices.Sum(a => a.AfterDed);
    }

    public class PaymentAdviceBulkPrintVm
    {
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public int? FID { get; set; }
        public int? SelectedVolume { get; set; }
        public string FactoryName { get; set; } = "ALL FACTORIES";

        public List<PaymentAdviceDetailVm> Advices { get; set; } = new List<PaymentAdviceDetailVm>();

        public int TotalAdvicesCount => Advices.Count;
        public int TotalBillsCount => Advices.Sum(a => a.Items.Count);
        public double GrandTotalAmount => Advices.Sum(a => a.TotalAmount);
        public double GrandTotalReceived => Advices.Sum(a => a.TotalReceived);
        public double GrandTotalTds => Advices.Sum(a => a.TotalTds);
        public double GrandTotalGst => Advices.Sum(a => a.TotalGst);
        public double GrandTotalDeduction => Advices.Sum(a => a.TotalDeduction);
        public double GrandTotalAfterDed => Advices.Sum(a => a.AfterDed);
    }
}

