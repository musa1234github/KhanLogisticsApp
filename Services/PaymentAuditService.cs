using System;
using System.Threading.Tasks;
using KhanLogistics.Models;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;

namespace KhanLogistics.Services
{
    public sealed class SharedPIdUsageInfo
    {
        public int PId { get; set; }
        public int OtherManualPaymentsCount { get; set; }
        public int RegularBillsCount { get; set; }
        public bool IsShared => OtherManualPaymentsCount > 0 || RegularBillsCount > 0;
    }

    /// <summary>
    /// Shared audit and PaymentTables dependency-inspection service.
    /// </summary>
    public static class PaymentAuditService
    {
        public static async Task<SharedPIdUsageInfo?> GetSharedPIdUsageAsync(
            TransportMgmtContext context,
            int? pid,
            int excludeManualPaymentId)
        {
            if (!pid.HasValue) return null;

            int otherManualCount = await context.TblManualBillPayments
                .AsNoTracking()
                .CountAsync(p => p.PId == pid.Value && p.ManualPaymentID != excludeManualPaymentId);

            int regularBillCount = await context.BillTables
                .AsNoTracking()
                .CountAsync(b => b.PId == pid.Value);

            return new SharedPIdUsageInfo
            {
                PId = pid.Value,
                OtherManualPaymentsCount = otherManualCount,
                RegularBillsCount = regularBillCount
            };
        }

        public static void AddManualPaymentAudit(
            TransportMgmtContext context,
            int manualBillId,
            string actionType,
            object? oldValues,
            object? newValues,
            string changedBy,
            DateTime changedDate)
        {
            context.TblManualBillAudits.Add(new TblManualBillAudit
            {
                ManualBillID = manualBillId,
                ActionType = actionType,
                OldValuesJson = oldValues != null ? JsonConvert.SerializeObject(oldValues) : null,
                NewValuesJson = newValues != null ? JsonConvert.SerializeObject(newValues) : null,
                ChangedBy = changedBy,
                ChangedDate = changedDate
            });
        }
    }
}
