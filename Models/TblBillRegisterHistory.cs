using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KhanLogistics.Models
{
    [Table("TblBillRegisterHistory")]
    public class TblBillRegisterHistory
    {
        [Key]
        public int HistoryID { get; set; }

        public int? BillID { get; set; }

        public int? ManualBillID { get; set; }

        public int BookId { get; set; }

        [Required]
        [StringLength(20)]
        public string ActionType { get; set; } = "REASSIGNED";

        public int? OldPageNumber { get; set; }

        public int? OldSerialNumber { get; set; }

        public int? OldPageLineNumber { get; set; }

        public int? NewPageNumber { get; set; }

        public int? NewSerialNumber { get; set; }

        public int? NewPageLineNumber { get; set; }

        [Required]
        [StringLength(500)]
        public string Reason { get; set; } = string.Empty;

        [Required]
        [StringLength(100)]
        public string ChangedBy { get; set; } = string.Empty;

        public DateTime ChangedDate { get; set; } = DateTime.Now;

        [ForeignKey("BillID")]
        public virtual BillTable? Bill { get; set; }

        [ForeignKey("ManualBillID")]
        public virtual TblManualBill? ManualBill { get; set; }
    }
}

