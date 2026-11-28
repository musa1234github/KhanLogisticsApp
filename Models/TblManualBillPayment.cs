using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KhanLogistics.Models
{
    [Table("TblManualBillPayments")]
    public class TblManualBillPayment
    {
        [Key]
        public int ManualPaymentID { get; set; }

        [Required]
        public int ManualBillID { get; set; }

        public int? PId { get; set; }

        [StringLength(100)]
        public string? PaymentReference { get; set; }

        [Required]
        public DateTime PaymentReceivedDate { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal PaymentReceivedAmount { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal TDSAmount { get; set; } = 0.00m;

        [Column(TypeName = "decimal(18,2)")]
        public decimal ShortageDeduction { get; set; } = 0.00m;

        public bool IsConfirmed { get; set; } = true;

        [Required]
        [StringLength(50)]
        public string Source { get; set; } = "ManualEntry";

        [StringLength(500)]
        public string? Remarks { get; set; }

        public DateTime CreatedDate { get; set; } = DateTime.Now;

        [Required]
        [StringLength(100)]
        public string CreatedBy { get; set; } = string.Empty;

        // Navigation Properties
        [ForeignKey("ManualBillID")]
        public virtual TblManualBill? ManualBill { get; set; }

        [ForeignKey("PId")]
        public virtual PaymentTable? PaymentTable { get; set; }
    }
}

