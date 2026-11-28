using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KhanLogistics.Models
{
    [Table("TblBillRegisterPage")]
    public class TblBillRegisterPage
    {
        [Key]
        public int PageId { get; set; }

        public int BookId { get; set; }

        public int PageNumber { get; set; }

        public int TotalBillsOnPage { get; set; } = 0;

        public bool IsPageLocked { get; set; } = false;

        public DateTime CreatedDate { get; set; } = DateTime.Now;

        [ForeignKey("BookId")]
        public virtual TblBillRegisterBook? Book { get; set; }
    }
}

