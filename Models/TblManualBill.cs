using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KhanLogistics.Models
{
    [Table("TblManualBills")]
    public class TblManualBill
    {
        [Key]
        public int ManualBillID { get; set; }

        [Required]
        public int FID { get; set; }

        [Required]
        [StringLength(150)]
        public string VendorName { get; set; } = string.Empty;

        [Required]
        [StringLength(100)]
        public string BillNum { get; set; } = string.Empty;

        [Required]
        public DateTime BillDate { get; set; }

        [Required]
        [StringLength(500)]
        public string BillDescription { get; set; } = string.Empty;

        [Column(TypeName = "decimal(18,2)")]
        public decimal TaxableAmount { get; set; }

        [Column(TypeName = "decimal(5,2)")]
        public decimal GstRate { get; set; } = 18.00m;

        [Column(TypeName = "decimal(18,2)")]
        public decimal GstAmount { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal ActualAmount { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal Deduction { get; set; } = 0.00m;

        [Column(TypeName = "decimal(18,2)")]
        public decimal FinalPrice { get; set; }

        public DateTime? GstDate { get; set; }

        [StringLength(100)]
        public string? ChallanNumber { get; set; }

        [StringLength(100)]
        public string? LRNumber { get; set; }

        [Column(TypeName = "decimal(18,3)")]
        public decimal? DispatchQuantity { get; set; }

        [StringLength(50)]
        public string? VehicleNumber { get; set; }

        [StringLength(500)]
        public string? Remarks { get; set; }

        public bool IsActive { get; set; } = true;

        public DateTime CreatedDate { get; set; } = DateTime.Now;

        [Required]
        [StringLength(100)]
        public string CreatedBy { get; set; } = string.Empty;

        public DateTime? ModifiedDate { get; set; }

        [StringLength(100)]
        public string? ModifiedBy { get; set; }

        // Revision & Supersession Tracking
        public bool IsSuperseded { get; set; } = false;

        public int? SupersededByManualBillID { get; set; }

        public int? OriginalManualBillID { get; set; }

        public int RevisionNumber { get; set; } = 0;

        public DateTime? RevisionDate { get; set; }

        [StringLength(500)]
        public string? RevisionReason { get; set; }

        [StringLength(500)]
        public string? PdfFilePath { get; set; }

        // Navigation Properties
        [ForeignKey("FID")]
        public virtual TblFactory? Factory { get; set; }

        [ForeignKey("SupersededByManualBillID")]
        public virtual TblManualBill? SupersededBy { get; set; }

        [ForeignKey("OriginalManualBillID")]
        public virtual TblManualBill? OriginalBill { get; set; }

        public virtual ICollection<TblManualBillPayment> Payments { get; set; } = new List<TblManualBillPayment>();
        public virtual ICollection<TblBillRegister> RegisterAssignments { get; set; } = new List<TblBillRegister>();
        public virtual ICollection<TblManualBillAudit> Audits { get; set; } = new List<TblManualBillAudit>();
    }
}

