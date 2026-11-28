using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KhanLogistics.Models;

namespace KhanLogistics.Services
{
    public enum DuplicateCheckSeverity
    {
        None = 0,
        WarningCanOverride = 1,
        HardBlock = 2
    }

    public sealed class DuplicateCheckOutcome
    {
        public DuplicateCheckSeverity Severity { get; set; } = DuplicateCheckSeverity.None;
        public string Category { get; set; } = "None"; // None, ExactReference, SameDateAmount, OverSettlement, TransposedAmount
        public string Message { get; set; } = string.Empty;
        public int? ConflictingPaymentId { get; set; }
    }

    public sealed class InBatchManualPaymentCandidate
    {
        public int RowNumber { get; set; }
        public int ManualBillID { get; set; }
        public string? BankRefNo { get; set; }
        public DateTime PaymentDate { get; set; }
        public decimal Received { get; set; }
        public decimal Tds { get; set; }
        public decimal Deduction { get; set; }
    }

    /// <summary>
    /// Shared duplicate-payment detection service across Manual, Regular, and FASTag workflows.
    /// Distinguishes exact reference duplicates (hard block) from same-date/amount, over-settlement,
    /// and transposed-digit near-amount entries (warning with explicit instalment confirmation).
    /// </summary>
    public static class PaymentDuplicateCheckService
    {
        public static bool AreTransposedDigits(decimal a, decimal b)
        {
            if (a <= 0 || b <= 0 || a == b) return false;
            string sa = new string(Math.Round(a, 2).ToString("0.00", CultureInfo.InvariantCulture).Where(char.IsDigit).OrderBy(c => c).ToArray());
            string sb = new string(Math.Round(b, 2).ToString("0.00", CultureInfo.InvariantCulture).Where(char.IsDigit).OrderBy(c => c).ToArray());
            return sa.Length >= 4 && sa == sb;
        }

        public static DuplicateCheckOutcome EvaluateManualBillPayment(
            TblManualBill bill,
            IReadOnlyCollection<TblManualBillPayment> existingConfirmedPayments,
            IReadOnlyCollection<InBatchManualPaymentCandidate> priorBatchRowsForBill,
            string? bankRef,
            DateTime paymentDate,
            decimal received,
            decimal tds,
            decimal deduction)
        {
            string trimmedRef = bankRef?.Trim() ?? string.Empty;

            // Tier 1: Exact Reference Match (Hard Block) — DB and current batch
            if (!string.IsNullOrWhiteSpace(trimmedRef))
            {
                var dbRefMatch = existingConfirmedPayments.FirstOrDefault(p =>
                    !string.IsNullOrWhiteSpace(p.PaymentReference) &&
                    string.Equals(p.PaymentReference.Trim(), trimmedRef, StringComparison.OrdinalIgnoreCase));
                if (dbRefMatch != null)
                {
                    return new DuplicateCheckOutcome
                    {
                        Severity = DuplicateCheckSeverity.HardBlock,
                        Category = "ExactReference",
                        ConflictingPaymentId = dbRefMatch.ManualPaymentID,
                        Message = $"Blocked: Reference '{trimmedRef}' already recorded (Payment ID {dbRefMatch.ManualPaymentID}, ₹{dbRefMatch.PaymentReceivedAmount:N2} on {dbRefMatch.PaymentReceivedDate:dd-MM-yyyy})."
                    };
                }

                var batchRefMatch = priorBatchRowsForBill.FirstOrDefault(r =>
                    !string.IsNullOrWhiteSpace(r.BankRefNo) &&
                    string.Equals(r.BankRefNo.Trim(), trimmedRef, StringComparison.OrdinalIgnoreCase));
                if (batchRefMatch != null)
                {
                    return new DuplicateCheckOutcome
                    {
                        Severity = DuplicateCheckSeverity.HardBlock,
                        Category = "ExactReference",
                        Message = $"Blocked: Duplicate reference '{trimmedRef}' also appears in Excel Row #{batchRefMatch.RowNumber}."
                    };
                }
            }

            // Tier 2: Same Date + Same Amount (Warning; user may confirm if genuine separate instalment)
            var dbDateAmtMatch = existingConfirmedPayments.FirstOrDefault(p =>
                p.PaymentReceivedDate.Date == paymentDate.Date &&
                Math.Abs(p.PaymentReceivedAmount - received) <= 1.00m);
            if (dbDateAmtMatch != null)
            {
                return new DuplicateCheckOutcome
                {
                    Severity = DuplicateCheckSeverity.WarningCanOverride,
                    Category = "SameDateAmount",
                    ConflictingPaymentId = dbDateAmtMatch.ManualPaymentID,
                    Message = $"Potential Duplicate: Payment of ₹{dbDateAmtMatch.PaymentReceivedAmount:N2} on {dbDateAmtMatch.PaymentReceivedDate:dd-MM-yyyy} already exists (Payment ID {dbDateAmtMatch.ManualPaymentID}, Ref: {dbDateAmtMatch.PaymentReference ?? "None"})."
                };
            }

            var batchDateAmtMatch = priorBatchRowsForBill.FirstOrDefault(r =>
                r.PaymentDate.Date == paymentDate.Date &&
                Math.Abs(r.Received - received) <= 1.00m);
            if (batchDateAmtMatch != null)
            {
                return new DuplicateCheckOutcome
                {
                    Severity = DuplicateCheckSeverity.WarningCanOverride,
                    Category = "SameDateAmount",
                    Message = $"Potential Duplicate: Same date ({paymentDate:dd-MM-yyyy}) and amount (₹{received:N2}) also appears in Excel Row #{batchDateAmtMatch.RowNumber}."
                };
            }

            // Tier 3: Transposed-Digit / Near-Amount Guard (catches Bill 461: 13,52,193 vs 13,25,193)
            foreach (var existing in existingConfirmedPayments)
            {
                bool isTransposed = AreTransposedDigits(existing.PaymentReceivedAmount, received);
                bool isNearAmount = existing.PaymentReceivedAmount > 0 &&
                    Math.Abs(existing.PaymentReceivedAmount - received) / existing.PaymentReceivedAmount <= 0.05m;

                if (isTransposed || isNearAmount)
                {
                    string reason = isTransposed ? "transposed-digit match" : "within 5% of existing payment";
                    return new DuplicateCheckOutcome
                    {
                        Severity = DuplicateCheckSeverity.WarningCanOverride,
                        Category = "TransposedAmount",
                        ConflictingPaymentId = existing.ManualPaymentID,
                        Message = $"Potential Duplicate / Typo ({reason}): Existing Payment ID {existing.ManualPaymentID} is ₹{existing.PaymentReceivedAmount:N2} on {existing.PaymentReceivedDate:dd-MM-yyyy} (Ref: {existing.PaymentReference ?? "None"})."
                    };
                }
            }

            // Tier 4: Over-Settlement Guard
            decimal existingSettled = existingConfirmedPayments.Sum(p => p.PaymentReceivedAmount + p.TDSAmount + p.ShortageDeduction);
            decimal batchSettled = priorBatchRowsForBill.Sum(r => r.Received + r.Tds + r.Deduction);
            decimal newSettled = received + tds + deduction;
            if (existingSettled + batchSettled + newSettled > bill.ActualAmount + 1.00m)
            {
                return new DuplicateCheckOutcome
                {
                    Severity = DuplicateCheckSeverity.WarningCanOverride,
                    Category = "OverSettlement",
                    Message = $"Over-Settlement Warning: Existing ₹{existingSettled + batchSettled:N2} + New ₹{newSettled:N2} exceeds Bill Actual Amount ₹{bill.ActualAmount:N2}."
                };
            }

            return new DuplicateCheckOutcome { Severity = DuplicateCheckSeverity.None };
        }
    }
}
