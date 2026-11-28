using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KhanLogistics.Models
{
    [Table("TblBillRegister")]
    public class TblBillRegister
    {
        [Key]
        public int RegisterAssignmentID { get; set; }

        public int? BillID { get; set; }

        public int? ManualBillID { get; set; }

        [Required]
        [StringLength(100)]
        public string BillNum { get; set; } = string.Empty;

        public int BookId { get; set; }

        public int DispatchYear { get; set; }

        public int DispatchMonth { get; set; }

        public int SerialNumber { get; set; }

        public int PageNumber { get; set; }

        public int PageLineNumber { get; set; } = 1;

        public bool IsLocked { get; set; } = false;

        public bool IsLateBill { get; set; } = false;

        public DateTime AssignedDate { get; set; } = DateTime.Now;

        [StringLength(100)]
        public string? AssignedBy { get; set; }

        [StringLength(255)]
        public string? Notes { get; set; }

        [ForeignKey("BillID")]
        public virtual BillTable? Bill { get; set; }

        [ForeignKey("ManualBillID")]
        public virtual TblManualBill? ManualBill { get; set; }

        [ForeignKey("BookId")]
        public virtual TblBillRegisterBook? Book { get; set; }
    }
}

