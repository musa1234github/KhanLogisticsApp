using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using KhanLogistics.Models.ViewModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace KhanLogistics.Models
{
    public partial class TransportMgmtContext : DbContext
    {
        public TransportMgmtContext()
        {
        }

        public TransportMgmtContext(DbContextOptions<TransportMgmtContext> options)
            : base(options)
        {
        }

        public virtual DbSet<TblDispatch> TblDispatches { get; set; } = null!;
        public virtual DbSet<TblFactory> TblFactories { get; set; } = null!;
        public virtual DbSet<TblFreight> TblFreights { get; set; } = null!;
        public virtual DbSet<SpGetDispatch> SpGetDispatches { get; set; } = null!;
        public virtual DbSet<Sp_QtyByDay> Sp_QtyByDay { get; set; } = null!;
        public virtual DbSet<Sp_QtyByMonth> Sp_QtyByMonth { get; set; } = null!;
        public virtual DbSet<SpCheckBill> SpCheckBill { get; set; } = null!;
        public virtual DbSet<SpBilldetail> SpBilldetails { get; set; } = null!;
        public virtual DbSet<SpExpoBilldetail> SpExpoBilldetail { get; set; } = null!;
        public virtual DbSet<SpCheckPaymentDetails> SpCheckPaymentDetails { get; set; } = null!;
        public virtual DbSet<SpPaymentByDate> SpPaymentByDate { get; set; } = null!;
        public virtual DbSet<SpOutStanding> SpOutStanding { get; set; } = null!;
        public virtual DbSet<BillDetailViewModel> BillDetailViewModels { get; set; } = null!;
        public virtual DbSet<TblUser> TblUsers { get; set; } = null!;
        public virtual DbSet<BillTable> BillTables { get; set; } = null!;
        public virtual DbSet<PaymentTable> PaymentTables { get; set; } = null!;
        public virtual DbSet<TblVehicle> TblVehicles { get; set; } = null!;
        public virtual DbSet<TblBillRegisterBook> TblBillRegisterBooks { get; set; } = null!;
        public virtual DbSet<TblBillRegisterPage> TblBillRegisterPages { get; set; } = null!;
        public virtual DbSet<TblBillRegister> TblBillRegisters { get; set; } = null!;
        public virtual DbSet<TblBillRegisterHistory> TblBillRegisterHistories { get; set; } = null!;
        public virtual DbSet<TblManualBill> TblManualBills { get; set; } = null!;
        public virtual DbSet<TblManualBillPayment> TblManualBillPayments { get; set; } = null!;
        public virtual DbSet<TblManualBillAudit> TblManualBillAudits { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<TblManualBill>(entity =>
            {
                entity.ToTable("TblManualBills");
                entity.HasKey(e => e.ManualBillID);

                entity.HasIndex(e => new { e.FID, e.VendorName, e.BillNum }, "UQ_TblManualBills_Active")
                      .IsUnique()
                      .HasFilter("[IsActive] = 1");

                entity.HasIndex(e => new { e.FID, e.BillDate }, "IX_TblManualBills_FID_BillDate");

                entity.Property(e => e.TaxableAmount).HasPrecision(18, 2);
                entity.Property(e => e.GstRate).HasPrecision(5, 2);
                entity.Property(e => e.GstAmount).HasPrecision(18, 2);
                entity.Property(e => e.ActualAmount).HasPrecision(18, 2);
                entity.Property(e => e.Deduction).HasPrecision(18, 2);
                entity.Property(e => e.FinalPrice).HasPrecision(18, 2);
                entity.Property(e => e.DispatchQuantity).HasPrecision(18, 3);

                entity.HasOne(d => d.Factory)
                      .WithMany()
                      .HasForeignKey(d => d.FID)
                      .OnDelete(DeleteBehavior.ClientSetNull)
                      .HasConstraintName("FK_TblManualBills_TblFactories");
            });

            modelBuilder.Entity<TblManualBillPayment>(entity =>
            {
                entity.ToTable("TblManualBillPayments");
                entity.HasKey(e => e.ManualPaymentID);

                entity.HasIndex(e => new { e.ManualBillID, e.PaymentReference }, "UQ_TblManualBillPayments_Ref")
                      .IsUnique()
                      .HasFilter("[PaymentReference] IS NOT NULL AND [PaymentReference] <> ''");

                entity.HasIndex(e => new { e.ManualBillID, e.IsConfirmed }, "IX_TblManualBillPayments_ManualBillID");

                entity.Property(e => e.PaymentReceivedAmount).HasPrecision(18, 2);
                entity.Property(e => e.TDSAmount).HasPrecision(18, 2);
                entity.Property(e => e.ShortageDeduction).HasPrecision(18, 2);

                entity.HasOne(d => d.ManualBill)
                      .WithMany(p => p.Payments)
                      .HasForeignKey(d => d.ManualBillID)
                      .OnDelete(DeleteBehavior.Cascade)
                      .HasConstraintName("FK_TblManualBillPayments_ManualBill");

                entity.HasOne(d => d.PaymentTable)
                      .WithMany()
                      .HasForeignKey(d => d.PId)
                      .OnDelete(DeleteBehavior.SetNull)
                      .HasConstraintName("FK_TblManualBillPayments_PaymentTables");
            });

            modelBuilder.Entity<TblManualBillAudit>(entity =>
            {
                entity.ToTable("TblManualBillAudit");
                entity.HasKey(e => e.AuditID);

                entity.HasOne(d => d.ManualBill)
                      .WithMany(p => p.Audits)
                      .HasForeignKey(d => d.ManualBillID)
                      .OnDelete(DeleteBehavior.Cascade)
                      .HasConstraintName("FK_TblManualBillAudit_ManualBill");
            });

            modelBuilder.Entity<TblBillRegisterBook>(entity =>
            {
                entity.ToTable("TblBillRegisterBook");
                entity.Property(e => e.RegisterVolume).HasDefaultValue(2);
            });

            modelBuilder.Entity<TblBillRegister>(entity =>
            {
                entity.ToTable("TblBillRegister");

                entity.HasIndex(e => e.BillID, "UQ_TblBillRegister_BillID")
                      .IsUnique()
                      .HasFilter("[BillID] IS NOT NULL");

                entity.HasIndex(e => e.ManualBillID, "UQ_TblBillRegister_ManualBillID")
                      .IsUnique()
                      .HasFilter("[ManualBillID] IS NOT NULL");

                entity.HasOne(d => d.ManualBill)
                      .WithMany(p => p.RegisterAssignments)
                      .HasForeignKey(d => d.ManualBillID)
                      .OnDelete(DeleteBehavior.ClientSetNull)
                      .HasConstraintName("FK_TblBillRegister_TblManualBills");
            });

            modelBuilder.Entity<TblBillRegisterHistory>(entity =>
            {
                entity.ToTable("TblBillRegisterHistory");

                entity.HasOne(d => d.ManualBill)
                      .WithMany()
                      .HasForeignKey(d => d.ManualBillID)
                      .OnDelete(DeleteBehavior.ClientSetNull)
                      .HasConstraintName("FK_TblBillRegisterHistory_TblManualBills");
            });
        }
    }
}
