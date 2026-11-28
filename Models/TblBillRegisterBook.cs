using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KhanLogistics.Models
{
    [Table("TblBillRegisterBook")]
    public class TblBillRegisterBook
    {
        [Key]
        public int BookId { get; set; }

        [Required]
        [StringLength(100)]
        public string BookName { get; set; } = string.Empty;

        public int? FID { get; set; }

        public int DispatchYear { get; set; }

        public int DispatchMonth { get; set; }

        public int RegisterVolume { get; set; } = 2;

        public int StartPageNumber { get; set; } = 1;

        public int? EndPageNumber { get; set; }

        public int RowsPerPage { get; set; } = 25;

        public bool IsLocked { get; set; } = false;

        public DateTime? LockedDate { get; set; }

        [StringLength(100)]
        public string? LockedBy { get; set; }

        public DateTime CreatedDate { get; set; } = DateTime.Now;

        public ICollection<TblBillRegister>? RegisterAssignments { get; set; }
    }
}

