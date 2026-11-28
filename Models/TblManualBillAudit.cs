using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KhanLogistics.Models
{
    [Table("TblManualBillAudit")]
    public class TblManualBillAudit
    {
        [Key]
        public int AuditID { get; set; }

        [Required]
        public int ManualBillID { get; set; }

        [Required]
        [StringLength(20)]
        public string ActionType { get; set; } = string.Empty; // INSERT, UPDATE, DEACTIVATE, PAYMENT_ADDED

        public string? OldValuesJson { get; set; }

        public string? NewValuesJson { get; set; }

        [Required]
        [StringLength(100)]
        public string ChangedBy { get; set; } = string.Empty;

        public DateTime ChangedDate { get; set; } = DateTime.Now;

        // Navigation Property
        [ForeignKey("ManualBillID")]
        public virtual TblManualBill? ManualBill { get; set; }
    }
}

