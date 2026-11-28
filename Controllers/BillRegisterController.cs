using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KhanLogistics.Models;
using KhanLogistics.Models.ViewModel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;
using OfficeOpenXml.Style;

namespace KhanLogistics.Controllers
{
    public class BillRegisterController : Controller
    {
        public const int PreAugVolumeNumber = 1;
        public const int MainVolumeNumber = 2;
        public const int AutoAssignStartYear = 2026;
        public const int PreAugEndMonth = 7;
        public const int AutoAssignStartMonth = 8;

        private static readonly ConcurrentDictionary<int, SemaphoreSlim> _factoryVolumeLocks = new();

        private readonly TransportMgmtContext _context;

        public BillRegisterController(TransportMgmtContext context)
        {
            _context = context;
        }

        /// <summary>
        /// Maps a billing/dispatch month to its permanent register volume:
        /// Volume 1 = Pre-August Register (Jan–Jul 2026)
        /// Volume 2 = Main Register (Aug 2026 onward)
        /// Pre-2026 months return null (remain read-only draft previews).
        /// </summary>
        public static int? GetRegisterVolumeForMonth(int year, int month)
        {
            if (year < 2000 || year > 2100 || month < 1 || month > 12) return null;
            if (year == AutoAssignStartYear && month >= 1 && month <= PreAugEndMonth)
                return PreAugVolumeNumber;
            if (year > AutoAssignStartYear || (year == AutoAssignStartYear && month >= AutoAssignStartMonth))
                return MainVolumeNumber;
            return null;
        }

        /// <summary>
        /// Automatic permanent page/serial assignment applies to both Volume 1 (Jan–Jul 2026)
        /// and Volume 2 (Aug 2026 onward). Pre-2026 months remain read-only draft previews.
        /// </summary>
        public static bool IsAutoAssignmentEligibleMonth(int year, int month)
            => GetRegisterVolumeForMonth(year, month).HasValue;

        public static int ResolveEffectiveVolume(int year, int month, int? requestedVolume)
        {
            if (requestedVolume is PreAugVolumeNumber or MainVolumeNumber)
                return requestedVolume.Value;
            return GetRegisterVolumeForMonth(year, month) ?? PreAugVolumeNumber;
        }

        public static string GetVolumeTitle(int volumeNumber) => volumeNumber switch
        {
            PreAugVolumeNumber => "VOLUME 1 — PRE-AUGUST REGISTER (JAN–JUL 2026)",
            MainVolumeNumber => "VOLUME 2 — MAIN REGISTER (AUG 2026 ONWARD)",
            _ => $"VOLUME {volumeNumber}"
        };

        public static string GetVolumeShortLabel(int volumeNumber) => volumeNumber switch
        {
            PreAugVolumeNumber => "Vol. 1 (Jan–Jul 2026)",
            MainVolumeNumber => "Vol. 2 (Aug 2026+)",
            _ => $"Vol. {volumeNumber}"
        };

        private static List<SelectListItem> BuildVolumeSelectList(int? requestedVolume) => new()
        {
            new SelectListItem { Value = "", Text = "Auto (By Month Period)", Selected = !requestedVolume.HasValue },
            new SelectListItem { Value = "1", Text = "Vol. 1 — Pre-Aug 2026 (Jan–Jul 2026)", Selected = requestedVolume == PreAugVolumeNumber },
            new SelectListItem { Value = "2", Text = "Vol. 2 — Main Register (Aug 2026 Onward)", Selected = requestedVolume == MainVolumeNumber }
        };

        // =========================================================================
        // 1. REGISTER PAGE MAPPING & ASSIGNMENT DASHBOARD
        // =========================================================================
        [Route("BillRegister")]
        [Route("BillRegister/Index")]
        [HttpGet]
        public async Task<IActionResult> Index(int? month, int? year, int? fid, int? volume = null, string? searchBill = null, string? highlightBill = null, int? focusBillId = null, int? focusManualBillId = null, bool noAutoAssign = false)
        {
            // Detect the noAutoAssign flag case‑insensitively (IIS query collection can be case‑sensitive)
            bool isNoAutoAssignFlag = Request.Query.Keys.Any(k => k.Equals("noAutoAssign", StringComparison.OrdinalIgnoreCase));
            // Use the flag if it exists, otherwise fall back to the bound bool value
            noAutoAssign = isNoAutoAssignFlag || noAutoAssign;

            string? trimmedSearch = string.IsNullOrWhiteSpace(searchBill) ? null : searchBill.Trim();
            string? trimmedHighlight = string.IsNullOrWhiteSpace(highlightBill) ? null : highlightBill.Trim();
            bool isSearchRequest = !string.IsNullOrEmpty(trimmedSearch);
            bool isFocusedView = !string.IsNullOrEmpty(trimmedHighlight) || focusBillId.HasValue || focusManualBillId.HasValue;

            int selectedYear = year ?? DateTime.Now.Year;
            int selectedMonth = (month is >= 1 and <= 12) ? month.Value : DateTime.Now.Month;

            // If user explicitly switched to Volume 1 without specifying month/year, open Jan 2026 cleanly
            if (volume == PreAugVolumeNumber && !month.HasValue && (!year.HasValue || selectedYear == 2026) && selectedMonth > PreAugEndMonth)
            {
                selectedYear = AutoAssignStartYear;
                selectedMonth = 1;
            }
            else if (volume == MainVolumeNumber && !month.HasValue && selectedYear == AutoAssignStartYear && selectedMonth < AutoAssignStartMonth)
            {
                selectedMonth = AutoAssignStartMonth;
            }

            // Load factories for filter and dictionary lookup (single query - avoids duplicate DB roundtrip)
            var factoriesList = await _context.TblFactories
                .AsNoTracking()
                .ToListAsync();

            ViewBag.Factories = factoriesList
                .Select(f => new SelectListItem { Value = f.FID.ToString(), Text = f.FactoryName, Selected = (f.FID == fid) })
                .ToList();

            var factoriesDict = factoriesList.ToDictionary(f => f.FID, f => f.FactoryName);

            ViewBag.SelectedMonth = selectedMonth;
            ViewBag.SelectedYear = selectedYear;
            ViewBag.SelectedFID = fid;
            ViewBag.SelectedVolume = volume;
            ViewBag.Volumes = BuildVolumeSelectList(volume);

            int? naturalVolume = GetRegisterVolumeForMonth(selectedYear, selectedMonth);
            int selectedVolume = ResolveEffectiveVolume(selectedYear, selectedMonth, volume);
            bool isCanonicalVolumeForMonth = !naturalVolume.HasValue || naturalVolume.Value == selectedVolume;
            bool isAutoAssignEligible = isCanonicalVolumeForMonth && IsAutoAssignmentEligibleMonth(selectedYear, selectedMonth);
            int autoAssignedCount = 0;

            // Search requests and explicit Open-in-Register navigation (highlightBill / focusBillId / noAutoAssign) must remain strictly read-only
            if (fid.HasValue && isAutoAssignEligible && !isSearchRequest && !noAutoAssign && !isFocusedView)
            {
                autoAssignedCount = await AssignUnassignedBillsForMonthInternalAsync(
                    _context, fid.Value, selectedYear, selectedMonth, User?.Identity?.Name ?? "Admin");
            }

            var model = new BillRegisterMappingVm
            {
                SelectedMonth = selectedMonth,
                SelectedYear = selectedYear,
                SelectedFID = fid,
                SelectedVolume = volume,
                ResolvedVolume = selectedVolume,
                VolumeTitle = GetVolumeTitle(selectedVolume),
                VolumeShortLabel = GetVolumeShortLabel(selectedVolume),
                IsCanonicalVolumeForMonth = isCanonicalVolumeForMonth,
                AutoAssignedCount = autoAssignedCount,
                IsAutoAssignEligibleMonth = IsAutoAssignmentEligibleMonth(selectedYear, selectedMonth),
                SearchBill = trimmedSearch,
                HighlightBill = trimmedHighlight,
                FocusBillId = focusBillId,
                FocusManualBillId = focusManualBillId
            };

            // Check if Book exists for the filtered factory & resolved volume
            var book = await _context.TblBillRegisterBooks
                .AsNoTracking()
                .FirstOrDefaultAsync(b => b.RegisterVolume == selectedVolume && b.DispatchYear == selectedYear && b.DispatchMonth == selectedMonth && b.FID == fid);

            if (book != null)
            {
                model.IsBookLocked = book.IsLocked;
                model.StartPageNumber = book.StartPageNumber;
                model.RowsPerPage = book.RowsPerPage;
            }
            else if (fid.HasValue)
            {
                // Calculate continuous start page strictly within this factory & register volume
                int maxAssignedPage = await _context.TblBillRegisters
                    .AsNoTracking()
                    .Where(r => r.Book != null && r.Book.FID == fid.Value && r.Book.RegisterVolume == selectedVolume)
                    .MaxAsync(r => (int?)r.PageNumber) ?? 0;

                int maxBookEndPage = await _context.TblBillRegisterBooks
                    .AsNoTracking()
                    .Where(b => b.FID == fid.Value && b.RegisterVolume == selectedVolume && b.EndPageNumber.HasValue)
                    .MaxAsync(b => b.EndPageNumber) ?? 0;

                model.StartPageNumber = Math.Max(maxAssignedPage, maxBookEndPage) + 1;
                if (model.StartPageNumber < 1) model.StartPageNumber = 1;
            }
            else
            {
                // All factories selected - page assignment is disabled until a specific factory is chosen
                model.StartPageNumber = 1;
            }

            if (fid.HasValue)
            {
                var otherVolumeBooks = await _context.TblBillRegisterBooks
                    .AsNoTracking()
                    .Where(b => b.FID == fid.Value && b.DispatchYear == selectedYear && b.DispatchMonth == selectedMonth && b.RegisterVolume != selectedVolume)
                    .ToListAsync();

                foreach (var ovb in otherVolumeBooks)
                {
                    int ovbCount = await _context.TblBillRegisters.AsNoTracking().CountAsync(r => r.BookId == ovb.BookId);
                    string endPg = ovb.EndPageNumber.HasValue ? ovb.EndPageNumber.Value.ToString("D2") : ovb.StartPageNumber.ToString("D2");
                    model.CrossVolumeNotices.Add(
                        $"Cross-Volume Record: {ovbCount} supplementary bill(s) for {DateTimeFormatInfo.CurrentInfo.GetAbbreviatedMonthName(selectedMonth).ToUpper()} {selectedYear} are locked separately in Vol. {ovb.RegisterVolume} ({ovb.BookName}, Page {ovb.StartPageNumber:D2}–{endPg}).");
                }
            }

            var startOfMonth = new DateTime(selectedYear, selectedMonth, 1);
            var startOfNextMonth = startOfMonth.AddMonths(1);

            var regBillQuery = _context.TblBillRegisters
                .Where(r => r.DispatchYear == selectedYear && r.DispatchMonth == selectedMonth && r.BillID.HasValue
                    && r.Book != null && r.Book.RegisterVolume == selectedVolume);

            if (fid.HasValue)
            {
                regBillQuery = regBillQuery.Where(r => r.Book != null && r.Book.FID == fid.Value);
            }

            var thisMonthRegisteredBillIds = await regBillQuery
                .AsNoTracking()
                .Select(r => r.BillID!.Value)
                .ToListAsync();

            // FAST INDEX SEEK: Leverage IX_TblDispatches_DispatchDate_BillID to get distinct BillIDs dispatched in this month
            var dispatchedBillQuery = _context.TblDispatches
                .AsNoTracking()
                .Where(d => d.DispatchDate >= startOfMonth && d.DispatchDate < startOfNextMonth && d.BillID.HasValue);

            if (fid.HasValue)
            {
                dispatchedBillQuery = dispatchedBillQuery.Where(d => d.bill != null && d.bill.FID == fid.Value);
            }

            var dispatchedBillIds = await dispatchedBillQuery
                .Select(d => d.BillID!.Value)
                .Distinct()
                .ToListAsync();

            var candidateBillsDict = await LoadSlimBillsWithDispatchesAsync(
                _context, dispatchedBillIds, fid, thisMonthRegisteredBillIds);
            var candidateBills = candidateBillsDict.Values.ToList();

            // Filter candidate bills: Include bills that are registered in this month's book,
            // OR bills that have at least one dispatch in the selected month & year
            var matchingBills = candidateBills.Where(b =>
            {
                if (thisMonthRegisteredBillIds.Contains(b.BillID)) return true;

                var validDispatches = b.tblDispatches?.Where(d => d.DispatchDate.HasValue).ToList() ?? new List<TblDispatch>();
                return validDispatches.Any(d => 
                    d.DispatchDate!.Value.Year == selectedYear && 
                    d.DispatchDate!.Value.Month == selectedMonth);
            }).OrderBy(b => b.BillDate).ThenBy(b => b.BillNum).ToList();

            // Load existing assignments from TblBillRegister (including Book details for cross-referencing)
            var billIds = matchingBills.Select(b => b.BillID).ToList();
            var existingAssignments = await _context.TblBillRegisters
                .Include(r => r.Book)
                .Where(r => r.BillID.HasValue && billIds.Contains(r.BillID.Value))
                .AsNoTracking()
                .ToDictionaryAsync(r => r.BillID!.Value, r => r);

            // Load payments if any linked via PId for payment confirmation
            var pIds = matchingBills.Where(b => b.PId.HasValue).Select(b => b.PId!.Value).Distinct().ToList();
            var paymentsDict = await _context.PaymentTables
                .Where(p => pIds.Contains(p.PId))
                .AsNoTracking()
                .ToDictionaryAsync(p => p.PId, p => p);

            foreach (var b in matchingBills)
            {
                existingAssignments.TryGetValue(b.BillID, out var assignment);

                // If bill is permanently assigned in TblBillRegister to a DIFFERENT month or year,
                // it belongs to that other month's register — do NOT project it here as a continuation entry!
                if (assignment != null && (assignment.DispatchYear != selectedYear || assignment.DispatchMonth != selectedMonth))
                {
                    continue;
                }

                // If user explicitly views a non-canonical volume (e.g. Vol. 2 in Jun 2026), show only items assigned to that volume.
                if (!isCanonicalVolumeForMonth && (assignment == null || assignment.Book?.RegisterVolume != selectedVolume))
                {
                    continue;
                }

                bool isCrossVolSupp = assignment != null && assignment.Book != null && assignment.Book.RegisterVolume != selectedVolume && assignment.DispatchYear == selectedYear && assignment.DispatchMonth == selectedMonth;
                bool isJsw = (b.FID == 3) || (b.FID.HasValue && factoriesDict.ContainsKey(b.FID.Value) && factoriesDict[b.FID.Value].Contains("JSW", StringComparison.OrdinalIgnoreCase));

                int itemPageNumber = assignment?.PageNumber ?? 0;
                int itemSerialNumber = assignment?.SerialNumber ?? 0;
                bool itemIsLocked = assignment?.IsLocked ?? false;
                bool itemIsLateBill = assignment?.IsLateBill ?? false;

                var line = BuildDispatchLineItem(
                    b, selectedYear, selectedMonth, isJsw, paymentsDict,
                    itemPageNumber, itemSerialNumber, itemIsLocked, itemIsLateBill,
                    volumeNumber: assignment?.Book?.RegisterVolume ?? selectedVolume);

                if (line != null)
                {
                    line.IsCrossVolumeSupplementary = isCrossVolSupp;
                    if (isCrossVolSupp && assignment?.Book != null)
                    {
                        line.CrossVolumeNumber = assignment.Book.RegisterVolume;
                        line.CrossVolumeBookName = assignment.Book.BookName;
                    }
                    model.Items.Add(line);
                }
            }

            // -----------------------------------------------------------------
            // INTEGRATE MANUAL BILLS (SECTION 6)
            // -----------------------------------------------------------------
            var manualBills = await _context.TblManualBills
                .Include(m => m.Payments)
                .Where(m => m.IsActive && (fid == null || m.FID == fid) && m.BillDate.Year == selectedYear && m.BillDate.Month == selectedMonth)
                .AsNoTracking()
                .ToListAsync();

            if (manualBills.Any())
            {
                var manualBillIds = manualBills.Select(m => m.ManualBillID).ToList();
                var manualAssignments = await _context.TblBillRegisters
                    .Include(r => r.Book)
                    .Where(r => r.ManualBillID.HasValue && manualBillIds.Contains(r.ManualBillID.Value))
                    .AsNoTracking()
                    .ToDictionaryAsync(r => r.ManualBillID!.Value, r => r);

                foreach (var mb in manualBills)
                {
                    manualAssignments.TryGetValue(mb.ManualBillID, out var assignment);

                    if (!isCanonicalVolumeForMonth && (assignment == null || assignment.Book?.RegisterVolume != selectedVolume))
                    {
                        continue;
                    }

                    bool isCrossVolSupp = assignment?.Book != null && assignment.Book.RegisterVolume != selectedVolume;
                    int itemVolume = assignment?.Book?.RegisterVolume ?? selectedVolume;
                    var line = BuildManualLineItem(
                        mb,
                        assignment?.PageNumber ?? 0,
                        assignment?.SerialNumber ?? 0,
                        assignment?.IsLocked ?? false,
                        assignment?.IsLateBill ?? false,
                        volumeNumber: itemVolume);
                    line.IsCrossVolumeSupplementary = isCrossVolSupp;
                    if (isCrossVolSupp && assignment?.Book != null)
                    {
                        line.CrossVolumeNumber = assignment.Book.RegisterVolume;
                        line.CrossVolumeBookName = assignment.Book.BookName;
                    }
                    model.Items.Add(line);
                }
            }

            // Sort items strictly by physical ledger sequence: PageNumber ASC, SerialNumber ASC,
            // then unassigned bills by EarliestDispatchDate -> BillDate -> BillNum
            model.Items = model.Items
                .OrderBy(i => i.PageNumber > 0 ? (i.IsCrossVolumeSupplementary ? int.MaxValue - 1 : i.PageNumber) : int.MaxValue)
                .ThenBy(i => i.SerialNumber > 0 ? i.SerialNumber : int.MaxValue)
                .ThenBy(i => i.EarliestDispatchDate ?? i.BillDate ?? DateTime.MaxValue)
                .ThenBy(i => i.BillDate ?? DateTime.MaxValue)
                .ThenBy(i => i.BillNum, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.BillID)
                .ThenBy(i => i.ManualBillID ?? 0)
                .ToList();

            model.TotalBillsCount = model.Items.Count;
            model.AssignedBillsCount = model.Items.Count(i => i.PageNumber > 0);
            model.UnassignedBillsCount = model.Items.Count(i => i.PageNumber == 0);

            // When opened via Global Search ("Open in Register"), focus the register table on ONLY the selected bill
            if (isFocusedView)
            {
                model.Items = model.Items.Where(i =>
                    (focusManualBillId.HasValue && i.ManualBillID == focusManualBillId.Value)
                    || (focusBillId.HasValue && !i.IsManualBill && i.BillID == focusBillId.Value)
                    || (!focusBillId.HasValue && !focusManualBillId.HasValue && !string.IsNullOrEmpty(trimmedHighlight)
                        && string.Equals(i.BillNum?.Trim(), trimmedHighlight, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }

            // Load factory-wise audited register books for page usage transparency via direct SQL projection (zero entity bloat)
            var auditBooks = await _context.TblBillRegisterBooks
                .Where(b => (fid == null || b.FID == fid) && (!volume.HasValue || b.RegisterVolume == selectedVolume))
                .OrderByDescending(b => b.RegisterVolume)
                .ThenByDescending(b => b.DispatchYear)
                .ThenByDescending(b => b.DispatchMonth)
                .ThenBy(b => b.FID)
                .Select(b => new RegisterBookAuditItem
                {
                    BookId = b.BookId,
                    BookName = b.BookName,
                    RegisterVolume = b.RegisterVolume,
                    FID = b.FID,
                    DispatchYear = b.DispatchYear,
                    DispatchMonth = b.DispatchMonth,
                    StartPageNumber = b.StartPageNumber,
                    EndPageNumber = b.EndPageNumber,
                    RowsPerPage = b.RowsPerPage,
                    IsLocked = b.IsLocked,
                    LockedDate = b.LockedDate,
                    LockedBy = b.LockedBy,
                    TotalBillsAssigned = b.RegisterAssignments.Count()
                })
                .AsNoTracking()
                .ToListAsync();

            foreach (var ab in auditBooks)
            {
                ab.FactoryName = (ab.FID.HasValue && factoriesDict.ContainsKey(ab.FID.Value)) ? factoriesDict[ab.FID.Value] : "All Factories";
            }
            model.AuditBooks = auditBooks;

            if (isSearchRequest)
            {
                model.SearchResults = await SearchBillsInternalAsync(
                    _context, trimmedSearch!, selectedYear, selectedMonth, factoriesDict);
            }

            return View(model);
        }

        /// <summary>
        /// Strictly read-only GLOBAL bill search across all dispatch months, years, factories, and register volumes.
        /// Never restricted by currently selected filters and never modifies any database records.
        /// </summary>
        private static async Task<List<BillRegisterSearchResultItem>> SearchBillsInternalAsync(
            TransportMgmtContext context,
            string searchTerm,
            int selectedYear,
            int selectedMonth,
            IReadOnlyDictionary<int, string> factoriesDict)
        {
            var regularBills = await context.BillTables
                .AsNoTracking()
                .Where(b => b.BillNum != null && b.BillNum.Contains(searchTerm))
                .Select(b => new { b.BillID, BillNum = b.BillNum!, b.BillDate, b.FID })
                .ToListAsync();

            var manualBills = await context.TblManualBills
                .AsNoTracking()
                .Where(m => m.IsActive && m.BillNum.Contains(searchTerm))
                .Select(m => new { m.ManualBillID, m.BillNum, m.BillDate, m.FID })
                .ToListAsync();

            var regularBillIds = regularBills.Select(b => b.BillID).ToList();
            var manualBillIds = manualBills.Select(m => m.ManualBillID).ToList();

            var regularAssignments = regularBillIds.Count > 0
                ? await context.TblBillRegisters
                    .Include(r => r.Book)
                    .AsNoTracking()
                    .Where(r => r.BillID.HasValue && regularBillIds.Contains(r.BillID.Value))
                    .ToDictionaryAsync(r => r.BillID!.Value, r => r)
                : new Dictionary<int, TblBillRegister>();

            var manualAssignments = manualBillIds.Count > 0
                ? await context.TblBillRegisters
                    .Include(r => r.Book)
                    .AsNoTracking()
                    .Where(r => r.ManualBillID.HasValue && manualBillIds.Contains(r.ManualBillID.Value))
                    .ToDictionaryAsync(r => r.ManualBillID!.Value, r => r)
                : new Dictionary<int, TblBillRegister>();

            // Query actual DispatchDate from TblDispatches for ALL matching regular bills
            var earliestDispatchDates = regularBillIds.Count > 0
                ? await context.TblDispatches
                    .AsNoTracking()
                    .Where(d => d.BillID.HasValue && regularBillIds.Contains(d.BillID.Value) && d.DispatchDate.HasValue)
                    .GroupBy(d => d.BillID!.Value)
                    .Select(g => new { BillID = g.Key, MinDate = g.Min(x => x.DispatchDate) })
                    .ToDictionaryAsync(x => x.BillID, x => x.MinDate)
                : new Dictionary<int, DateTime?>();

            var results = new List<BillRegisterSearchResultItem>();

            foreach (var b in regularBills)
            {
                regularAssignments.TryGetValue(b.BillID, out var assignment);
                earliestDispatchDates.TryGetValue(b.BillID, out var minDispDate);

                // Dispatch Month/Year comes from assignment or TblDispatches.DispatchDate (never derived from BillDate)
                int? dispYear = assignment?.DispatchYear ?? minDispDate?.Year;
                int? dispMonth = assignment?.DispatchMonth ?? minDispDate?.Month;

                int? itemVolume = assignment?.Book?.RegisterVolume
                    ?? ((dispYear.HasValue && dispMonth.HasValue) ? GetRegisterVolumeForMonth(dispYear.Value, dispMonth.Value) : null);

                int? effectiveFid = b.FID ?? assignment?.Book?.FID;
                string factoryName = (effectiveFid.HasValue && factoriesDict.TryGetValue(effectiveFid.Value, out var fname))
                    ? fname
                    : "-";

                string status = assignment == null
                    ? "Unassigned"
                    : (assignment.IsLocked ? "Locked" : "Assigned");

                results.Add(new BillRegisterSearchResultItem
                {
                    BillID = b.BillID,
                    BillNum = b.BillNum,
                    BillDate = b.BillDate,
                    DispatchDate = minDispDate,
                    DispatchYear = dispYear,
                    DispatchMonth = dispMonth,
                    FID = effectiveFid,
                    FactoryName = factoryName,
                    RegisterVolume = itemVolume,
                    PageNumber = assignment?.PageNumber ?? 0,
                    SerialNumber = assignment?.SerialNumber ?? 0,
                    AssignmentStatus = status,
                    IsLocked = assignment?.IsLocked ?? false,
                    IsLateBill = assignment?.IsLateBill ?? false,
                    BookName = assignment?.Book?.BookName,
                    DiffersFromSelectedMonth = dispYear != selectedYear || dispMonth != selectedMonth
                });
            }

            foreach (var m in manualBills)
            {
                manualAssignments.TryGetValue(m.ManualBillID, out var assignment);

                int dispYear = assignment?.DispatchYear ?? m.BillDate.Year;
                int dispMonth = assignment?.DispatchMonth ?? m.BillDate.Month;
                int? itemVolume = assignment?.Book?.RegisterVolume ?? GetRegisterVolumeForMonth(dispYear, dispMonth);

                string factoryName = factoriesDict.TryGetValue(m.FID, out var fname) ? fname : "-";
                string status = assignment == null
                    ? "Unassigned"
                    : (assignment.IsLocked ? "Locked" : "Assigned");

                results.Add(new BillRegisterSearchResultItem
                {
                    ManualBillID = m.ManualBillID,
                    BillNum = m.BillNum,
                    BillDate = m.BillDate,
                    DispatchDate = null,
                    DispatchYear = dispYear,
                    DispatchMonth = dispMonth,
                    FID = m.FID,
                    FactoryName = factoryName,
                    RegisterVolume = itemVolume,
                    PageNumber = assignment?.PageNumber ?? 0,
                    SerialNumber = assignment?.SerialNumber ?? 0,
                    AssignmentStatus = status,
                    IsLocked = assignment?.IsLocked ?? false,
                    IsLateBill = assignment?.IsLateBill ?? false,
                    BookName = assignment?.Book?.BookName,
                    DiffersFromSelectedMonth = dispYear != selectedYear || dispMonth != selectedMonth
                });
            }

            return results
                .OrderByDescending(r => string.Equals(r.BillNum, searchTerm, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(r => r.DispatchYear ?? 0)
                .ThenByDescending(r => r.DispatchMonth ?? 0)
                .ThenBy(r => r.BillNum, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private sealed record AutoAssignCandidate(
            bool IsManual,
            int EntityId,
            string BillNum,
            DateTime EarliestDispatchDate,
            DateTime BillDate);

        // =========================================================================
        // 2A. CONTROLLED LATE BILL ASSIGNMENT
        // =========================================================================
        [Route("BillRegister/AssignLateBills")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AssignLateBills(int month, int year, int? fid, int? volume = null)
        {
            if (!fid.HasValue)
            {
                TempData["ErrorMessage"] = "Factory selection is mandatory before assigning bills.";
                return RedirectToAction(nameof(Index), new { month, year, volume });
            }

            if (!IsAutoAssignmentEligibleMonth(year, month))
            {
                TempData["InfoMessage"] = "Months prior to January 2026 are kept in Draft Preview mode, preserving permanent volume sequences.";
                return RedirectToAction(nameof(Index), new { month, year, fid, volume });
            }

            try
            {
                int count = await AssignUnassignedBillsForMonthInternalAsync(_context, fid.Value, year, month, User?.Identity?.Name ?? "Admin");
                if (count > 0)
                {
                    int targetVol = GetRegisterVolumeForMonth(year, month) ?? MainVolumeNumber;
                    TempData["SuccessMessage"] = $"Successfully assigned {count} late/supplementary bill(s) to Vol. {targetVol} using continuous factory serials and pages without disturbing existing locked records.";
                }
                else
                {
                    TempData["InfoMessage"] = "All eligible bills for this factory and month are already assigned.";
                }
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Failed to assign late bills: {ex.Message}";
            }

            return RedirectToAction(nameof(Index), new { month, year, fid, volume });
        }

        public static async Task AutoAssignForBillsAsync(
            TransportMgmtContext context,
            IEnumerable<int> billIds,
            string userName)
        {
            var distinctBillIds = billIds?.Where(id => id > 0).Distinct().ToList();
            if (distinctBillIds == null || !distinctBillIds.Any()) return;

            var billFactories = await context.BillTables
                .AsNoTracking()
                .Where(b => b.FID.HasValue && distinctBillIds.Contains(b.BillID))
                .Select(b => new { b.BillID, FID = b.FID!.Value })
                .ToListAsync();

            if (!billFactories.Any()) return;

            var billMinDates = await context.TblDispatches
                .AsNoTracking()
                .Where(d => d.BillID.HasValue && distinctBillIds.Contains(d.BillID.Value)
                            && d.DispatchDate.HasValue && d.DispatchDate.Value.Year >= 2000 && d.DispatchDate.Value.Year <= 2100)
                .GroupBy(d => d.BillID!.Value)
                .Select(g => new { BillID = g.Key, MinDate = g.Min(x => x.DispatchDate!.Value) })
                .ToDictionaryAsync(x => x.BillID, x => x.MinDate);

            var targets = billFactories
                .Where(bf => billMinDates.TryGetValue(bf.BillID, out var minDate)
                             && IsAutoAssignmentEligibleMonth(minDate.Year, minDate.Month))
                .Select(bf =>
                {
                    var minDate = billMinDates[bf.BillID];
                    return (bf.FID, Year: minDate.Year, Month: minDate.Month);
                })
                .Distinct()
                .OrderBy(t => t.FID)
                .ThenBy(t => t.Year)
                .ThenBy(t => t.Month)
                .ToList();

            foreach (var target in targets)
            {
                await AssignUnassignedBillsForMonthInternalAsync(
                    context, target.FID, target.Year, target.Month, userName);
            }
        }

        public static async Task<int> AssignUnassignedBillsForMonthInternalAsync(
            TransportMgmtContext context,
            int fid,
            int year,
            int month,
            string userName,
            int? preferredRowsPerPage = null,
            bool enforceAutoStartMonth = true)
        {
            if (fid <= 0 || year < 2000 || year > 2100 || month < 1 || month > 12) return 0;

            int? resolvedVolume = GetRegisterVolumeForMonth(year, month);
            if (enforceAutoStartMonth && !resolvedVolume.HasValue) return 0;
            int targetVolume = resolvedVolume ?? MainVolumeNumber;

            // Within Pre-August Volume 1 (Jan–Jul 2026), always ensure earlier months (1..month)
            // are assigned in chronological order before the requested month so pages run strictly Jan->Jul.
            var monthsToProcess = (targetVolume == PreAugVolumeNumber && year == AutoAssignStartYear)
                ? Enumerable.Range(1, month).ToList()
                : new List<int> { month };

            // Fast lock-free pre-check: avoid SemaphoreSlim / SQL transaction / sp_getapplock when zero unassigned bills exist.
            bool hasPotentialCandidates = await HasAnyPotentialCandidatesAsync(
                context, fid, year, monthsToProcess.First(), monthsToProcess.Last());
            if (!hasPotentialCandidates) return 0;

            string actorName = string.IsNullOrWhiteSpace(userName)
                ? "Admin"
                : (userName.Length > 100 ? userName.Substring(0, 100) : userName);

            int lockKey = (fid * 10) + targetVolume;
            var semaphore = _factoryVolumeLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await semaphore.WaitAsync();
            try
            {
                int totalAssignedCount = 0;
                var strategy = context.Database.CreateExecutionStrategy();
                await strategy.ExecuteAsync(async () =>
                {
                    totalAssignedCount = 0;
                    using var transaction = await context.Database.BeginTransactionAsync();
                    try
                    {
                        if (context.Database.IsSqlServer())
                        {
                            string lockResource = $"BillRegister_AutoAssign_FID_{fid}_VOL_{targetVolume}";
                            await context.Database.ExecuteSqlInterpolatedAsync(
                                $"DECLARE @lockRes INT; EXEC @lockRes = sp_getapplock @Resource = {lockResource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000; IF @lockRes < 0 THROW 51000, 'Timed out waiting for Bill Register factory volume sequence lock.', 1;");
                        }

                        DateTime now = DateTime.Now;

                        foreach (int targetMonth in monthsToProcess)
                        {
                            var candidates = await CollectAutoAssignCandidatesAsync(context, fid, year, targetMonth);
                            if (candidates.Count == 0) continue;

                            var (maxFactorySerial, maxFactoryPage) = await ComputeFactorySequencesAsync(context, fid, targetVolume);

                            var book = await context.TblBillRegisterBooks
                                .FirstOrDefaultAsync(b => b.RegisterVolume == targetVolume
                                    && b.DispatchYear == year
                                    && b.DispatchMonth == targetMonth
                                    && b.FID == fid);

                            bool wasAlreadyLocked = book?.IsLocked ?? false;
                            int? effectivePreferredRows = (targetMonth == month) ? preferredRowsPerPage : null;
                            int rowsPerPage = ResolveRowsPerPage(book, effectivePreferredRows);

                            if (book == null)
                            {
                                book = await CreateLockedRegisterBookAsync(
                                    context, fid, year, targetMonth, targetVolume, maxFactoryPage + 1, rowsPerPage, actorName, now);
                            }

                            var lastBookAssignment = await context.TblBillRegisters
                                .AsNoTracking()
                                .Where(r => r.BookId == book.BookId)
                                .OrderByDescending(r => r.PageNumber)
                                .ThenByDescending(r => r.PageLineNumber)
                                .FirstOrDefaultAsync();

                            int currentSerial = maxFactorySerial + 1;
                            int currentPage;
                            int currentLine;

                            if (lastBookAssignment != null)
                            {
                                if (lastBookAssignment.PageLineNumber < rowsPerPage)
                                {
                                    currentPage = lastBookAssignment.PageNumber;
                                    currentLine = lastBookAssignment.PageLineNumber + 1;
                                }
                                else
                                {
                                    maxFactoryPage = Math.Max(maxFactoryPage, Math.Max(lastBookAssignment.PageNumber, book.EndPageNumber ?? 0));
                                    currentPage = maxFactoryPage + 1;
                                    currentLine = 1;
                                }
                            }
                            else
                            {
                                int safeStartPage = Math.Max(1, maxFactoryPage + 1);
                                if (!book.IsLocked || book.StartPageNumber < safeStartPage)
                                {
                                    book.StartPageNumber = safeStartPage;
                                }
                                if (!wasAlreadyLocked && effectivePreferredRows.HasValue && effectivePreferredRows.Value >= 5 && effectivePreferredRows.Value <= 100)
                                {
                                    rowsPerPage = effectivePreferredRows.Value;
                                    book.RowsPerPage = rowsPerPage;
                                }
                                currentPage = book.StartPageNumber;
                                currentLine = 1;
                            }

                            var affectedPages = new HashSet<int>();
                            int maxAssignedPageInRun = currentPage;
                            string historyAction = wasAlreadyLocked ? "LATE_BILL" : "ASSIGNED";
                            string historyReason = wasAlreadyLocked
                                ? $"Automatic late/supplementary addition to locked Vol. {targetVolume} register"
                                : $"Automatic continuous physical page & serial assignment (Vol. {targetVolume})";
                            string? notes = wasAlreadyLocked ? $"Late/Supplementary addition to locked Vol. {targetVolume} register" : null;

                            foreach (var item in candidates)
                            {
                                if (currentLine > rowsPerPage)
                                {
                                    maxFactoryPage = Math.Max(maxFactoryPage, currentPage);
                                    currentPage = maxFactoryPage + 1;
                                    currentLine = 1;
                                }

                                context.TblBillRegisters.Add(new TblBillRegister
                                {
                                    BillID = item.IsManual ? null : item.EntityId,
                                    ManualBillID = item.IsManual ? item.EntityId : null,
                                    BillNum = item.BillNum,
                                    BookId = book.BookId,
                                    DispatchYear = year,
                                    DispatchMonth = targetMonth,
                                    SerialNumber = currentSerial,
                                    PageNumber = currentPage,
                                    PageLineNumber = currentLine,
                                    IsLocked = true,
                                    IsLateBill = wasAlreadyLocked,
                                    AssignedDate = now,
                                    AssignedBy = actorName,
                                    Notes = notes
                                });

                                context.TblBillRegisterHistories.Add(new TblBillRegisterHistory
                                {
                                    BillID = item.IsManual ? null : item.EntityId,
                                    ManualBillID = item.IsManual ? item.EntityId : null,
                                    BookId = book.BookId,
                                    ActionType = historyAction,
                                    OldPageNumber = null,
                                    OldSerialNumber = null,
                                    OldPageLineNumber = null,
                                    NewPageNumber = currentPage,
                                    NewSerialNumber = currentSerial,
                                    NewPageLineNumber = currentLine,
                                    Reason = historyReason,
                                    ChangedBy = actorName,
                                    ChangedDate = now
                                });

                                affectedPages.Add(currentPage);
                                maxAssignedPageInRun = Math.Max(maxAssignedPageInRun, currentPage);
                                currentSerial++;
                                currentLine++;
                            }

                            book.EndPageNumber = Math.Max(book.EndPageNumber ?? 0, maxAssignedPageInRun);
                            book.IsLocked = true;
                            if (!book.LockedDate.HasValue) book.LockedDate = now;
                            if (string.IsNullOrEmpty(book.LockedBy)) book.LockedBy = actorName;

                            await context.SaveChangesAsync();
                            await UpsertRegisterPagesAsync(context, book.BookId, affectedPages, now);
                            await context.SaveChangesAsync();

                            totalAssignedCount += candidates.Count;
                        }

                        await transaction.CommitAsync();
                    }
                    catch
                    {
                        await transaction.RollbackAsync();
                        throw;
                    }
                });

                return totalAssignedCount;
            }
            finally
            {
                semaphore.Release();
            }
        }

        private static async Task<bool> HasAnyPotentialCandidatesAsync(
            TransportMgmtContext context,
            int fid,
            int year,
            int fromMonth,
            int toMonth)
        {
            var rangeStart = new DateTime(year, fromMonth, 1);
            var rangeEndExclusive = new DateTime(year, toMonth, 1).AddMonths(1);

            bool hasDispatched = await context.BillTables
                .AsNoTracking()
                .AnyAsync(b => b.FID == fid
                    && !context.TblBillRegisters.Any(r => r.BillID == b.BillID)
                    && context.TblDispatches.Any(d => d.BillID == b.BillID
                        && d.DispatchDate >= rangeStart
                        && d.DispatchDate < rangeEndExclusive));

            if (hasDispatched) return true;

            return await context.TblManualBills
                .AsNoTracking()
                .AnyAsync(m => m.IsActive
                    && m.FID == fid
                    && m.BillDate >= rangeStart
                    && m.BillDate < rangeEndExclusive
                    && !context.TblBillRegisters.Any(r => r.ManualBillID == m.ManualBillID));
        }

        private static async Task<List<AutoAssignCandidate>> CollectAutoAssignCandidatesAsync(
            TransportMgmtContext context, int fid, int year, int month)
        {
            var startOfMonth = new DateTime(year, month, 1);
            var startOfNextMonth = startOfMonth.AddMonths(1);
            var minValidDate = new DateTime(2000, 1, 1);
            var maxValidDateExclusive = new DateTime(2101, 1, 1);

            // Slim SQL pre-filter: only unassigned imported bills for this factory with a dispatch in [startOfMonth, startOfNextMonth)
            var rawCandidateBills = await context.BillTables
                .AsNoTracking()
                .Where(b => b.FID == fid
                    && !context.TblBillRegisters.Any(r => r.BillID == b.BillID)
                    && context.TblDispatches.Any(d => d.BillID == b.BillID && d.DispatchDate >= startOfMonth && d.DispatchDate < startOfNextMonth))
                .Select(b => new { b.BillID, b.BillNum, b.BillDate })
                .ToListAsync();

            var candidates = new List<AutoAssignCandidate>();
            if (rawCandidateBills.Any())
            {
                var candidateBillIds = rawCandidateBills.Select(b => b.BillID).ToList();
                var earliestByBillId = await context.TblDispatches
                    .AsNoTracking()
                    .Where(d => d.BillID.HasValue
                        && candidateBillIds.Contains(d.BillID.Value)
                        && d.DispatchDate.HasValue
                        && d.DispatchDate.Value >= minValidDate
                        && d.DispatchDate.Value < maxValidDateExclusive)
                    .GroupBy(d => d.BillID!.Value)
                    .Select(g => new { BillID = g.Key, EarliestDate = g.Min(d => d.DispatchDate!.Value) })
                    .ToDictionaryAsync(x => x.BillID, x => x.EarliestDate);

                foreach (var b in rawCandidateBills)
                {
                    if (!earliestByBillId.TryGetValue(b.BillID, out var earliestDispatchDate)) continue;
                    if (earliestDispatchDate.Year != year || earliestDispatchDate.Month != month) continue;

                    string safeBillNum = (b.BillNum ?? "").Length > 100 ? b.BillNum!.Substring(0, 100) : (b.BillNum ?? "");
                    candidates.Add(new AutoAssignCandidate(false, b.BillID, safeBillNum, earliestDispatchDate, b.BillDate ?? earliestDispatchDate));
                }
            }

            var manualBills = await context.TblManualBills
                .AsNoTracking()
                .Where(m => m.IsActive
                    && m.FID == fid
                    && m.BillDate >= startOfMonth
                    && m.BillDate < startOfNextMonth
                    && !context.TblBillRegisters.Any(r => r.ManualBillID == m.ManualBillID))
                .Select(m => new { m.ManualBillID, m.BillNum, m.BillDate })
                .ToListAsync();

            foreach (var mb in manualBills)
            {
                string safeBillNum = (mb.BillNum ?? "").Length > 100 ? mb.BillNum!.Substring(0, 100) : (mb.BillNum ?? "");
                candidates.Add(new AutoAssignCandidate(true, mb.ManualBillID, safeBillNum, mb.BillDate, mb.BillDate));
            }

            return candidates
                .OrderBy(c => c.EarliestDispatchDate)
                .ThenBy(c => c.BillDate)
                .ThenBy(c => c.BillNum, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.IsManual ? 1 : 0)
                .ThenBy(c => c.EntityId)
                .ToList();
        }

        /// <summary>
        /// Loads minimal scalar BillTable and TblDispatch columns without wide nvarchar(max) columns
        /// or LEFT JOIN ORDER BY memory grants so SQL Server never stalls on RESOURCE_SEMAPHORE.
        /// </summary>
        private static async Task<Dictionary<int, BillTable>> LoadSlimBillsWithDispatchesAsync(
            TransportMgmtContext context,
            IReadOnlyCollection<int> dispatchedBillIds,
            int? fid,
            IReadOnlyCollection<int>? alwaysIncludeBillIds = null)
        {
            var alwaysIncludeSet = alwaysIncludeBillIds != null
                ? alwaysIncludeBillIds.ToHashSet()
                : new HashSet<int>();

            var allIds = dispatchedBillIds.Union(alwaysIncludeSet).Distinct().ToList();
            if (!allIds.Any()) return new Dictionary<int, BillTable>();

            var slimBills = await context.BillTables
                .AsNoTracking()
                .Where(b => allIds.Contains(b.BillID))
                .Select(b => new
                {
                    b.BillID,
                    b.BillNum,
                    b.BillDate,
                    b.FID,
                    b.PId,
                    b.PaymentReceived,
                    b.Tds,
                    b.GstDate
                })
                .ToListAsync();

            var result = new Dictionary<int, BillTable>(slimBills.Count);
            foreach (var b in slimBills)
            {
                if (fid.HasValue && b.FID != fid.Value && !alwaysIncludeSet.Contains(b.BillID))
                {
                    continue;
                }

                result[b.BillID] = new BillTable
                {
                    BillID = b.BillID,
                    BillNum = b.BillNum,
                    BillDate = b.BillDate,
                    FID = b.FID,
                    PId = b.PId,
                    PaymentReceived = b.PaymentReceived,
                    Tds = b.Tds,
                    GstDate = b.GstDate,
                    tblDispatches = new List<TblDispatch>()
                };
            }

            if (result.Count == 0) return result;

            var loadedIds = result.Keys.ToList();
            var slimDispatches = await context.TblDispatches
                .AsNoTracking()
                .Where(d => d.BillID.HasValue && loadedIds.Contains(d.BillID.Value))
                .Select(d => new
                {
                    BillID = d.BillID!.Value,
                    d.DispatchDate,
                    d.DispatchQuantity,
                    d.UnitPrice,
                    d.FinalPrice,
                    d.TotalValue
                })
                .ToListAsync();

            foreach (var d in slimDispatches)
            {
                if (result.TryGetValue(d.BillID, out var bill))
                {
                    bill.tblDispatches!.Add(new TblDispatch
                    {
                        BillID = d.BillID,
                        DispatchDate = d.DispatchDate,
                        DispatchQuantity = d.DispatchQuantity,
                        UnitPrice = d.UnitPrice,
                        FinalPrice = d.FinalPrice,
                        TotalValue = d.TotalValue
                    });
                }
            }

            return result;
        }

        private static async Task<(int MaxSerial, int MaxPage)> ComputeFactorySequencesAsync(
            TransportMgmtContext context, int fid, int registerVolume)
        {
            var factoryBooks = await context.TblBillRegisterBooks
                .AsNoTracking()
                .Where(b => b.FID == fid && b.RegisterVolume == registerVolume)
                .Select(b => new { b.BookId, b.EndPageNumber })
                .ToListAsync();
            var factoryBookIds = factoryBooks.Select(b => b.BookId).ToList();

            int maxSerial = 0;
            int maxAssignedPage = 0;
            if (factoryBookIds.Any())
            {
                maxSerial = await context.TblBillRegisters
                    .AsNoTracking()
                    .Where(r => factoryBookIds.Contains(r.BookId))
                    .MaxAsync(r => (int?)r.SerialNumber) ?? 0;

                maxAssignedPage = await context.TblBillRegisters
                    .AsNoTracking()
                    .Where(r => factoryBookIds.Contains(r.BookId))
                    .MaxAsync(r => (int?)r.PageNumber) ?? 0;
            }

            int maxBookEndPage = factoryBooks.Any() ? factoryBooks.Max(b => b.EndPageNumber ?? 0) : 0;
            return (maxSerial, Math.Max(maxAssignedPage, maxBookEndPage));
        }

        private static int ResolveRowsPerPage(TblBillRegisterBook? book, int? preferredRowsPerPage)
        {
            if (book != null && book.RowsPerPage >= 5 && book.RowsPerPage <= 100) return book.RowsPerPage;
            if (preferredRowsPerPage.HasValue && preferredRowsPerPage.Value >= 5 && preferredRowsPerPage.Value <= 100) return preferredRowsPerPage.Value;
            return 25;
        }

        private static async Task<TblBillRegisterBook> CreateLockedRegisterBookAsync(
            TransportMgmtContext context, int fid, int year, int month, int registerVolume, int startPage, int rowsPerPage, string actorName, DateTime now)
        {
            var factory = await context.TblFactories.AsNoTracking().FirstOrDefaultAsync(f => f.FID == fid);
            string factoryName = factory?.FactoryName ?? $"FACTORY-{fid}";
            string baseBookName = $"{factoryName} - {DateTimeFormatInfo.CurrentInfo.GetAbbreviatedMonthName(month).ToUpper()} {year}";
            string bookName = registerVolume == PreAugVolumeNumber ? $"{baseBookName} (VOL-1)" : baseBookName;
            if (bookName.Length > 100) bookName = bookName.Substring(0, 100);

            var book = new TblBillRegisterBook
            {
                BookName = bookName,
                FID = fid,
                DispatchYear = year,
                DispatchMonth = month,
                RegisterVolume = registerVolume,
                StartPageNumber = Math.Max(1, startPage),
                RowsPerPage = rowsPerPage,
                IsLocked = true,
                LockedDate = now,
                LockedBy = actorName,
                CreatedDate = now
            };
            context.TblBillRegisterBooks.Add(book);
            await context.SaveChangesAsync();
            return book;
        }

        private static async Task UpsertRegisterPagesAsync(
            TransportMgmtContext context, int bookId, IEnumerable<int> affectedPages, DateTime now)
        {
            foreach (int p in affectedPages)
            {
                int billsOnPage = await context.TblBillRegisters
                    .CountAsync(r => r.BookId == bookId && r.PageNumber == p);

                var existingPage = await context.TblBillRegisterPages
                    .FirstOrDefaultAsync(pg => pg.BookId == bookId && pg.PageNumber == p);

                if (existingPage == null)
                {
                    context.TblBillRegisterPages.Add(new TblBillRegisterPage
                    {
                        BookId = bookId,
                        PageNumber = p,
                        TotalBillsOnPage = billsOnPage,
                        IsPageLocked = true,
                        CreatedDate = now
                    });
                }
                else
                {
                    existingPage.TotalBillsOnPage = billsOnPage;
                    existingPage.IsPageLocked = true;
                }
            }
        }

        // =========================================================================
        // 2B. ASSIGN AND LOCK OPERATION (UNIFIED WITH AUTOMATIC ENGINE)
        // =========================================================================
        [Route("BillRegister/AssignAndLock")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AssignAndLock(int month, int year, int startPage, int rowsPerPage, int? fid, int? volume = null)
        {
            if (!fid.HasValue)
            {
                TempData["ErrorMessage"] = "Factory selection is mandatory before Assign & Lock. Each factory must have its own independent physical Bill Register book and continuous page-number sequence.";
                return RedirectToAction(nameof(Index), new { month, year, volume });
            }

            if (!IsAutoAssignmentEligibleMonth(year, month))
            {
                TempData["InfoMessage"] = "Months prior to January 2026 are kept in Draft Preview mode, preserving permanent factory volume sequences.";
                return RedirectToAction(nameof(Index), new { month, year, fid, volume });
            }

            try
            {
                int targetVolume = GetRegisterVolumeForMonth(year, month) ?? MainVolumeNumber;
                int count = await AssignUnassignedBillsForMonthInternalAsync(
                    _context, fid.Value, year, month, User?.Identity?.Name ?? "Admin", preferredRowsPerPage: rowsPerPage);

                if (count > 0)
                {
                    var book = await _context.TblBillRegisterBooks
                        .AsNoTracking()
                        .FirstOrDefaultAsync(b => b.RegisterVolume == targetVolume && b.FID == fid.Value && b.DispatchYear == year && b.DispatchMonth == month);
                    string factoryName = (await _context.TblFactories.AsNoTracking().FirstOrDefaultAsync(f => f.FID == fid.Value))?.FactoryName ?? $"FACTORY-{fid.Value}";
                    TempData["SuccessMessage"] = $"Successfully assigned and locked {count} bill(s) in Vol. {targetVolume} across physical pages {book?.StartPageNumber ?? 1} to {book?.EndPageNumber ?? 1} for {factoryName} - {DateTimeFormatInfo.CurrentInfo.GetMonthName(month)} {year}.";
                }
                else
                {
                    TempData["InfoMessage"] = "All eligible bills for this factory and month are already assigned.";
                }
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Failed to assign and lock register pages: {ex.Message}";
            }

            return RedirectToAction(nameof(Index), new { month, year, fid, volume });
        }

        // =========================================================================
        // 3. PRINT / PREVIEW BILL DETAILS REGISTER (AUTO-ASSIGNS ELIGIBLE VOLUMES UNLESS DRAFTPREVIEW=TRUE)
        // =========================================================================
        [Route("BillRegister/Print")]
        [HttpGet]
        public async Task<IActionResult> Print(int? month, int? year, int? fid, int? page, bool draftPreview = false, int? volume = null)
        {
            int selectedYear = year ?? DateTime.Now.Year;
            int selectedMonth = (month is >= 1 and <= 12) ? month.Value : DateTime.Now.Month;

            ViewBag.Factories = await _context.TblFactories
                .AsNoTracking()
                .Select(f => new SelectListItem { Value = f.FID.ToString(), Text = f.FactoryName, Selected = (fid.HasValue && f.FID == fid.Value) })
                .ToListAsync();

            ViewBag.SelectedMonth = selectedMonth;
            ViewBag.SelectedYear = selectedYear;
            ViewBag.SelectedFID = fid;
            ViewBag.SelectedVolume = volume;
            ViewBag.Volumes = BuildVolumeSelectList(volume);

            int? naturalVolume = GetRegisterVolumeForMonth(selectedYear, selectedMonth);
            int selectedVolume = ResolveEffectiveVolume(selectedYear, selectedMonth, volume);
            bool isCanonicalVolumeForMonth = naturalVolume.HasValue && naturalVolume.Value == selectedVolume;

            int autoAssignedCount = 0;
            if (fid.HasValue && !draftPreview && isCanonicalVolumeForMonth && IsAutoAssignmentEligibleMonth(selectedYear, selectedMonth))
            {
                autoAssignedCount = await AssignUnassignedBillsForMonthInternalAsync(
                    _context, fid.Value, selectedYear, selectedMonth, User?.Identity?.Name ?? "Admin");
            }

            var printVm = await LoadRegisterPrintDataAsync(selectedMonth, selectedYear, fid, page, draftPreview, autoAssignedCount, volume);

            if (printVm.RequiresFactorySelection)
            {
                ViewBag.WarningMessage = "Please select a specific Factory / Transporter before previewing or printing the Bill Details Register. Factories cannot be combined onto a shared register.";
            }
            else if (!printVm.Pages.Any())
            {
                ViewBag.WarningMessage = $"No bills found for {printVm.FactoryName} in {printVm.MonthYearHeading} ({printVm.VolumeShortLabel}).";
            }

            return View(printVm);
        }

        // =========================================================================
        // 4. EXCEL EXPORT (ENTIRE REGISTER - AUTO-ASSIGNS ELIGIBLE VOLUMES UNLESS DRAFTPREVIEW=TRUE)
        // =========================================================================
        [Route("BillRegister/ExportToExcel")]
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(int? month, int? year, int? fid, bool draftPreview = false, int? volume = null)
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            int selectedYear = year ?? DateTime.Now.Year;
            int selectedMonth = (month is >= 1 and <= 12) ? month.Value : DateTime.Now.Month;

            int? naturalVolume = GetRegisterVolumeForMonth(selectedYear, selectedMonth);
            int selectedVolume = ResolveEffectiveVolume(selectedYear, selectedMonth, volume);
            bool isCanonicalVolumeForMonth = naturalVolume.HasValue && naturalVolume.Value == selectedVolume;

            int autoAssignedCount = 0;
            if (fid.HasValue && !draftPreview && isCanonicalVolumeForMonth && IsAutoAssignmentEligibleMonth(selectedYear, selectedMonth))
            {
                autoAssignedCount = await AssignUnassignedBillsForMonthInternalAsync(
                    _context, fid.Value, selectedYear, selectedMonth, User?.Identity?.Name ?? "Admin");
            }

            // Load every page and bill in the selected register volume (page = null)
            var printVm = await LoadRegisterPrintDataAsync(selectedMonth, selectedYear, fid, null, draftPreview, autoAssignedCount, volume);

            if (printVm.RequiresFactorySelection)
            {
                TempData["ErrorMessage"] = "Factory selection is mandatory before exporting the Bill Details Register. Please select a single factory first.";
                return RedirectToAction(nameof(Index), new { month = printVm.Month, year = printVm.Year, volume });
            }

            using var package = new ExcelPackage();
            string sheetName = string.IsNullOrWhiteSpace(printVm.FactoryName) || printVm.FactoryName == "ALL FACTORIES"
                ? $"V{printVm.ResolvedVolume}_Register_{printVm.MonthYearHeading.Replace(" ", "_")}"
                : $"V{printVm.ResolvedVolume}_{printVm.FactoryName}_{printVm.MonthYearHeading.Replace(" ", "_")}";

            if (sheetName.Length > 31) sheetName = sheetName.Substring(0, 31);
            sheetName = string.Concat(sheetName.Split(Path.GetInvalidFileNameChars())).Replace("-", "_");

            var ws = package.Workbook.Worksheets.Add(sheetName);

            // Title Banner (Row 1)
            ws.Cells["A1:M1"].Merge = true;
            ws.Cells["A1"].Value = $"KHAN LOGISTICS – BILL DETAILS REGISTER ({printVm.VolumeTitle})";
            ws.Cells["A1"].Style.Font.Bold = true;
            ws.Cells["A1"].Style.Font.Size = 14;
            ws.Cells["A1"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
            ws.Cells["A1"].Style.VerticalAlignment = ExcelVerticalAlignment.Center;
            ws.Cells["A1"].Style.Fill.PatternType = ExcelFillStyle.Solid;
            ws.Cells["A1"].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(33, 37, 41)); // Dark
            ws.Cells["A1"].Style.Font.Color.SetColor(Color.White);
            ws.Row(1).Height = 28;

            // Subtitle Banner (Row 2)
            ws.Cells["A2:M2"].Merge = true;
            ws.Cells["A2"].Value = $"PERIOD: {printVm.MonthYearHeading}   |   {printVm.VolumeShortLabel.ToUpper()}   |   FACTORY: {printVm.FactoryName.ToUpper()}   |   STATUS: {printVm.StatusText}";
            ws.Cells["A2"].Style.Font.Bold = true;
            ws.Cells["A2"].Style.Font.Size = 11;
            ws.Cells["A2"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
            ws.Cells["A2"].Style.VerticalAlignment = ExcelVerticalAlignment.Center;
            ws.Cells["A2"].Style.Fill.PatternType = ExcelFillStyle.Solid;
            ws.Cells["A2"].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(233, 236, 239)); // Light gray
            ws.Cells["A2"].Style.Font.Color.SetColor(Color.FromArgb(33, 37, 41));
            ws.Row(2).Height = 22;

            int currentRow = 4;
            if (printVm.CrossVolumeNotices.Any())
            {
                ws.Cells["A3:M3"].Merge = true;
                ws.Cells["A3"].Value = string.Join(" | ", printVm.CrossVolumeNotices);
                ws.Cells["A3"].Style.Font.Italic = true;
                ws.Cells["A3"].Style.Font.Size = 9;
                ws.Cells["A3"].Style.Font.Color.SetColor(Color.FromArgb(102, 77, 3));
                ws.Cells["A3"].Style.Fill.PatternType = ExcelFillStyle.Solid;
                ws.Cells["A3"].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(255, 243, 205));
                ws.Cells["A3"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                ws.Row(3).Height = 20;
                currentRow = 5;
            }

            string[] headers = {
                "BILL NO.", "BILL DATE", "LR", "QTY.", "TAXABLE", "ACTUAL AMOUNT",
                "R. DATE", "R. AMOUNT", "TDS", "SIGN", "GST (18%)", "R. DATE", "SIGN"
            };

            if (!printVm.Pages.Any())
            {
                ws.Cells[$"A{currentRow}:M{currentRow}"].Merge = true;
                ws.Cells[$"A{currentRow}"].Value = $"No bills found for {printVm.FactoryName.ToUpper()} in {printVm.MonthYearHeading} ({printVm.VolumeShortLabel}).";
                ws.Cells[$"A{currentRow}"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                ws.Cells[$"A{currentRow}"].Style.Font.Italic = true;
            }

            foreach (var pageGroup in printVm.Pages)
            {
                // Page Header Banner
                ws.Cells[currentRow, 1, currentRow, 13].Merge = true;
                ws.Cells[currentRow, 1].Value = $"{pageGroup.PageBadgeLabel}   —   {printVm.FactoryName.ToUpper()} ({printVm.MonthYearHeading})";
                ws.Cells[currentRow, 1].Style.Font.Bold = true;
                ws.Cells[currentRow, 1].Style.Font.Size = 11;
                ws.Cells[currentRow, 1].Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
                ws.Cells[currentRow, 1].Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                ws.Cells[currentRow, 1].Style.Fill.PatternType = ExcelFillStyle.Solid;
                ws.Cells[currentRow, 1].Style.Fill.BackgroundColor.SetColor(
                    pageGroup.IsDraftPreview
                        ? Color.FromArgb(255, 243, 205) // Soft amber for unassigned draft preview sheets
                        : Color.FromArgb(217, 226, 243)); // Soft blue for locked ledger pages
                for (int c = 1; c <= 13; c++)
                {
                    ws.Cells[currentRow, c].Style.Border.BorderAround(ExcelBorderStyle.Thin);
                }
                ws.Row(currentRow).Height = 22;
                currentRow++;

                // 13 Column Headers
                for (int c = 0; c < headers.Length; c++)
                {
                    var cell = ws.Cells[currentRow, c + 1];
                    cell.Value = headers[c];
                    cell.Style.Font.Bold = true;
                    cell.Style.Font.Size = 10;
                    cell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    cell.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                    cell.Style.Border.BorderAround(ExcelBorderStyle.Thin);
                    cell.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    cell.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(242, 242, 242));
                }
                ws.Row(currentRow).Height = 22;
                currentRow++;

                // Data Rows
                foreach (var item in pageGroup.Items)
                {
                    string billDisplay = item.BillNum;
                    if (item.IsManualBill)
                    {
                        billDisplay = $"{item.BillNum} ({item.BillDescription})";
                    }
                    if (item.PageNumber > 0)
                    {
                        billDisplay = $"{billDisplay} [Page {item.PageNumber}]";
                    }

                    ws.Cells[currentRow, 1].Value = billDisplay;
                    ws.Cells[currentRow, 2].Value = item.BillDateDisplay;
                    ws.Cells[currentRow, 3].Value = item.LrCount;
                    ws.Cells[currentRow, 4].Value = item.Quantity;
                    ws.Cells[currentRow, 5].Value = item.FinalPrice;
                    ws.Cells[currentRow, 6].Value = item.FinalAmount;
                    ws.Cells[currentRow, 7].Value = item.IsPaymentConfirmed && item.PaymentReceivedDate.HasValue ? item.PaymentReceivedDateDisplay : "";

                    if (item.IsPaymentConfirmed && item.PaymentReceivedAmount.HasValue)
                        ws.Cells[currentRow, 8].Value = item.PaymentReceivedAmount.Value;
                    else
                        ws.Cells[currentRow, 8].Value = "";

                    if (item.IsPaymentConfirmed && item.Tds.HasValue)
                        ws.Cells[currentRow, 9].Value = item.Tds.Value;
                    else
                        ws.Cells[currentRow, 9].Value = "";

                    ws.Cells[currentRow, 10].Value = ""; // SIGN

                    if (item.Gst.HasValue)
                        ws.Cells[currentRow, 11].Value = item.Gst.Value;
                    else
                        ws.Cells[currentRow, 11].Value = 0.0;

                    ws.Cells[currentRow, 12].Value = item.GstReceivedDateDisplay;
                    ws.Cells[currentRow, 13].Value = ""; // SIGN

                    // Formatting
                    ws.Cells[currentRow, 1].Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
                    ws.Cells[currentRow, 2].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    ws.Cells[currentRow, 3].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    ws.Cells[currentRow, 4].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    ws.Cells[currentRow, 5].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    ws.Cells[currentRow, 6].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    ws.Cells[currentRow, 6].Style.Font.Bold = true;
                    ws.Cells[currentRow, 7].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    ws.Cells[currentRow, 8].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    ws.Cells[currentRow, 9].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    ws.Cells[currentRow, 10].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    ws.Cells[currentRow, 11].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    ws.Cells[currentRow, 12].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    ws.Cells[currentRow, 13].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                    ws.Cells[currentRow, 4].Style.Numberformat.Format = "#,##0.00";
                    ws.Cells[currentRow, 5].Style.Numberformat.Format = "#,##0.00";
                    ws.Cells[currentRow, 6].Style.Numberformat.Format = "#,##0.00";
                    if (item.IsPaymentConfirmed && item.PaymentReceivedAmount.HasValue)
                        ws.Cells[currentRow, 8].Style.Numberformat.Format = "#,##0.00";
                    if (item.IsPaymentConfirmed && item.Tds.HasValue)
                        ws.Cells[currentRow, 9].Style.Numberformat.Format = "#,##0.00";
                    ws.Cells[currentRow, 11].Style.Numberformat.Format = "#,##0.00";

                    for (int c = 1; c <= 13; c++)
                    {
                        ws.Cells[currentRow, c].Style.Border.BorderAround(ExcelBorderStyle.Thin);
                    }

                    currentRow++;
                }

                // Page Subtotal Row
                ws.Cells[currentRow, 1, currentRow, 3].Merge = true;
                ws.Cells[currentRow, 1].Value = pageGroup.PageTotalLabel;
                ws.Cells[currentRow, 1].Style.Font.Bold = true;
                ws.Cells[currentRow, 1].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;

                ws.Cells[currentRow, 4].Value = pageGroup.PageTotalQuantity;
                ws.Cells[currentRow, 5].Value = pageGroup.PageTotalFinalPrice;
                ws.Cells[currentRow, 6].Value = pageGroup.PageTotalFinalAmount;
                ws.Cells[currentRow, 7].Value = "";
                ws.Cells[currentRow, 8].Value = pageGroup.PageTotalReceivedAmount;
                ws.Cells[currentRow, 9].Value = pageGroup.PageTotalTds;
                ws.Cells[currentRow, 10].Value = "";
                ws.Cells[currentRow, 11].Value = pageGroup.PageTotalGst;
                ws.Cells[currentRow, 12].Value = "";
                ws.Cells[currentRow, 13].Value = "";

                for (int c = 4; c <= 11; c++)
                {
                    if (c != 7 && c != 10)
                    {
                        ws.Cells[currentRow, c].Style.Numberformat.Format = "#,##0.00";
                        ws.Cells[currentRow, c].Style.Font.Bold = true;
                        ws.Cells[currentRow, c].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    }
                }

                for (int c = 1; c <= 13; c++)
                {
                    ws.Cells[currentRow, c].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    ws.Cells[currentRow, c].Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                    ws.Cells[currentRow, c].Style.Fill.PatternType = ExcelFillStyle.Solid;
                    ws.Cells[currentRow, c].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(241, 243, 245));
                }

                currentRow += 2;
            }

            // Register Grand Total Row
            if (printVm.Pages.Any())
            {
                ws.Cells[currentRow, 1, currentRow, 3].Merge = true;
                ws.Cells[currentRow, 1].Value = $"REGISTER GRAND TOTAL ({printVm.GrandTotalBills} BILLS):";
                ws.Cells[currentRow, 1].Style.Font.Bold = true;
                ws.Cells[currentRow, 1].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;

                ws.Cells[currentRow, 4].Value = printVm.GrandTotalQuantity;
                ws.Cells[currentRow, 5].Value = printVm.GrandTotalFinalPrice;
                ws.Cells[currentRow, 6].Value = printVm.GrandTotalFinalAmount;
                ws.Cells[currentRow, 7].Value = "";
                ws.Cells[currentRow, 8].Value = printVm.GrandTotalReceivedAmount;
                ws.Cells[currentRow, 9].Value = printVm.GrandTotalTds;
                ws.Cells[currentRow, 10].Value = "";
                ws.Cells[currentRow, 11].Value = printVm.GrandTotalGst;
                ws.Cells[currentRow, 12].Value = "";
                ws.Cells[currentRow, 13].Value = "";

                for (int c = 4; c <= 11; c++)
                {
                    if (c != 7 && c != 10)
                    {
                        ws.Cells[currentRow, c].Style.Numberformat.Format = "#,##0.00";
                        ws.Cells[currentRow, c].Style.Font.Bold = true;
                        ws.Cells[currentRow, c].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    }
                }

                for (int c = 1; c <= 13; c++)
                {
                    ws.Cells[currentRow, c].Style.Border.Top.Style = ExcelBorderStyle.Medium;
                    ws.Cells[currentRow, c].Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                    ws.Cells[currentRow, c].Style.Fill.PatternType = ExcelFillStyle.Solid;
                    ws.Cells[currentRow, c].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(220, 225, 230));
                }
            }

            // Auto-fit column widths with minimum standards
            ws.Cells[ws.Dimension.Address].AutoFitColumns();
            for (int c = 1; c <= 13; c++)
            {
                if (ws.Column(c).Width < 12) ws.Column(c).Width = 12;
            }
            ws.Column(1).Width = Math.Max(ws.Column(1).Width, 24);
            ws.Column(5).Width = Math.Max(ws.Column(5).Width, 14);
            ws.Column(6).Width = Math.Max(ws.Column(6).Width, 16);
            ws.Column(11).Width = Math.Max(ws.Column(11).Width, 14);

            var fileBytes = package.GetAsByteArray();
            string cleanFactory = string.IsNullOrWhiteSpace(printVm.FactoryName) ? "ALL_FACTORIES" : printVm.FactoryName.Replace(" ", "_");
            string fileName = $"BillDetailsRegister_{cleanFactory}_{printVm.MonthYearHeading.Replace(" ", "_")}.xlsx";

            return File(fileBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        // =========================================================================
        // 5. HELPER: LOAD REGISTER DATA FOR PRINT & EXCEL (SHARED LOGIC)
        // =========================================================================
        private async Task<BillRegisterPrintVm> LoadRegisterPrintDataAsync(
            int? month,
            int? year,
            int? fid,
            int? page,
            bool draftPreview = false,
            int autoAssignedCount = 0,
            int? requestedVolume = null)
        {
            int selectedYear = year ?? DateTime.Now.Year;
            int selectedMonth = (month is >= 1 and <= 12) ? month.Value : DateTime.Now.Month;

            string monthName = DateTimeFormatInfo.CurrentInfo.GetAbbreviatedMonthName(selectedMonth).ToUpper();
            string monthYearHeading = $"{monthName} - {selectedYear}";

            int? naturalVolume = GetRegisterVolumeForMonth(selectedYear, selectedMonth);
            int selectedVolume = ResolveEffectiveVolume(selectedYear, selectedMonth, requestedVolume);
            bool isCanonicalVolumeForMonth = !naturalVolume.HasValue || naturalVolume.Value == selectedVolume;

            var printVm = new BillRegisterPrintVm
            {
                Month = selectedMonth,
                Year = selectedYear,
                MonthYearHeading = monthYearHeading,
                FID = fid,
                SelectedVolume = requestedVolume,
                ResolvedVolume = selectedVolume,
                VolumeTitle = GetVolumeTitle(selectedVolume),
                VolumeShortLabel = GetVolumeShortLabel(selectedVolume),
                IsCanonicalVolumeForMonth = isCanonicalVolumeForMonth,
                IsDraftPreviewRequested = draftPreview,
                IsPreAutoAssignCutoffMonth = !IsAutoAssignmentEligibleMonth(selectedYear, selectedMonth),
                AutoAssignedCount = autoAssignedCount
            };

            // SAFEGUARD: Require explicit selection of a single factory so independent factory registers never mix
            if (!fid.HasValue)
            {
                printVm.RequiresFactorySelection = true;
                printVm.FactoryName = "SELECT FACTORY";
                return printVm;
            }

            var factory = await _context.TblFactories
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.FID == fid.Value);
            if (factory != null)
            {
                printVm.FactoryName = factory.FactoryName;
            }

            var book = await _context.TblBillRegisterBooks
                .AsNoTracking()
                .FirstOrDefaultAsync(b => b.RegisterVolume == selectedVolume && b.DispatchYear == selectedYear && b.DispatchMonth == selectedMonth && b.FID == fid.Value);

            var otherVolumeBooks = await _context.TblBillRegisterBooks
                .AsNoTracking()
                .Where(b => b.FID == fid.Value && b.DispatchYear == selectedYear && b.DispatchMonth == selectedMonth && b.RegisterVolume != selectedVolume)
                .ToListAsync();

            foreach (var ovb in otherVolumeBooks)
            {
                int ovbCount = await _context.TblBillRegisters.AsNoTracking().CountAsync(r => r.BookId == ovb.BookId);
                string endPg = ovb.EndPageNumber.HasValue ? ovb.EndPageNumber.Value.ToString("D2") : ovb.StartPageNumber.ToString("D2");
                printVm.CrossVolumeNotices.Add(
                    $"{ovbCount} supplementary bill(s) for {monthYearHeading} are locked separately in Vol. {ovb.RegisterVolume} ({ovb.BookName}, Page {ovb.StartPageNumber:D2}–{endPg}).");
            }

            if (book != null)
            {
                printVm.BookName = book.BookName;
                printVm.StartPageNumber = book.StartPageNumber;
                printVm.EndPageNumber = book.EndPageNumber;
                printVm.RowsPerPage = book.RowsPerPage > 0 ? book.RowsPerPage : 25;
            }

            int rowsPerPage = printVm.RowsPerPage > 0 ? printVm.RowsPerPage : 25;

            // STRICT READ-ONLY QUERY: Load ALL permanent assignments for this factory-month book first
            // (Apply optional ?page= filter at the end so deduplication sees every locked bill.)
            List<TblBillRegister> assignments = new List<TblBillRegister>();
            if (book != null)
            {
                assignments = await _context.TblBillRegisters
                    .Where(r => r.BookId == book.BookId && r.DispatchYear == selectedYear && r.DispatchMonth == selectedMonth)
                    .OrderBy(r => r.PageNumber)
                    .ThenBy(r => r.SerialNumber)
                    .AsNoTracking()
                    .ToListAsync();
            }

            var assignedHereBillIds = assignments
                .Where(r => r.BillID.HasValue)
                .Select(r => r.BillID!.Value)
                .ToHashSet();

            var assignedHereManualIds = assignments
                .Where(r => r.ManualBillID.HasValue)
                .Select(r => r.ManualBillID!.Value)
                .ToHashSet();

            // Load dispatch-eligible bills for this factory in the selected dispatch month (strictly read-only)
            var startOfMonth = new DateTime(selectedYear, selectedMonth, 1);
            var startOfNextMonth = startOfMonth.AddMonths(1);

            var dispatchedBillIds = await _context.TblDispatches
                .AsNoTracking()
                .Where(d => d.DispatchDate >= startOfMonth
                    && d.DispatchDate < startOfNextMonth
                    && d.BillID.HasValue
                    && d.bill != null
                    && d.bill.FID == fid.Value)
                .Select(d => d.BillID!.Value)
                .Distinct()
                .ToListAsync();

            var billsDict = await LoadSlimBillsWithDispatchesAsync(
                _context, dispatchedBillIds, fid.Value, assignedHereBillIds);

            var factoryDispatchedBillIds = dispatchedBillIds
                .Where(id => billsDict.TryGetValue(id, out var b) && b.FID == fid.Value)
                .ToList();

            // Look up ANY existing TblBillRegister entries for candidate dispatched bills across all months
            // so already-assigned bills are not re-listed under unassigned draft preview.
            var existingBillAssignmentsAnywhere = factoryDispatchedBillIds.Any()
                ? await _context.TblBillRegisters
                    .Include(r => r.Book)
                    .Where(r => r.BillID.HasValue && factoryDispatchedBillIds.Contains(r.BillID.Value))
                    .AsNoTracking()
                    .ToDictionaryAsync(r => r.BillID!.Value, r => r)
                : new Dictionary<int, TblBillRegister>();

            // Active manual bills belonging to this factory & month + any manual bill already locked into this book
            var allCandidateManualBills = await _context.TblManualBills
                .Include(m => m.Payments)
                .Where(m => m.IsActive && m.FID == fid.Value && m.BillDate.Year == selectedYear && m.BillDate.Month == selectedMonth)
                .AsNoTracking()
                .ToListAsync();

            var candidateManualIdsSet = allCandidateManualBills.Select(m => m.ManualBillID).ToHashSet();
            var assignedExtraManualIds = assignedHereManualIds.Where(id => !candidateManualIdsSet.Contains(id)).ToList();
            if (assignedExtraManualIds.Any())
            {
                var extraManualBills = await _context.TblManualBills
                    .Include(m => m.Payments)
                    .Where(m => assignedExtraManualIds.Contains(m.ManualBillID))
                    .AsNoTracking()
                    .ToListAsync();
                allCandidateManualBills.AddRange(extraManualBills);
            }

            var manualBillsDict = allCandidateManualBills.ToDictionary(m => m.ManualBillID, m => m);
            var candidateManualIds = manualBillsDict.Keys.ToList();

            var existingManualAssignmentsAnywhere = candidateManualIds.Any()
                ? await _context.TblBillRegisters
                    .Where(r => r.ManualBillID.HasValue && candidateManualIds.Contains(r.ManualBillID.Value))
                    .AsNoTracking()
                    .ToDictionaryAsync(r => r.ManualBillID!.Value, r => r)
                : new Dictionary<int, TblBillRegister>();

            // Load linked payments across BOTH assigned and unassigned bills
            var pIds = billsDict.Values
                .Where(b => b.PId.HasValue)
                .Select(b => b.PId!.Value)
                .Distinct()
                .ToList();

            var paymentsDict = pIds.Any()
                ? await _context.PaymentTables
                    .Where(p => pIds.Contains(p.PId))
                    .AsNoTracking()
                    .ToDictionaryAsync(p => p.PId, p => p)
                : new Dictionary<int, PaymentTable>();

            bool isFactoryJsw = (fid.Value == 3) || printVm.FactoryName.Contains("JSW", StringComparison.OrdinalIgnoreCase);

            // -----------------------------------------------------------------
            // STEP 1: RENDER EXISTING LOCKED / PERMANENT PAGES FIRST (UNCHANGED)
            // -----------------------------------------------------------------
            int resolvedBookVolume = book?.RegisterVolume ?? selectedVolume;
            foreach (var pGroup in assignments.GroupBy(a => a.PageNumber).OrderBy(g => g.Key))
            {
                var pageModel = new BillRegisterPageGroup
                {
                    RegisterVolume = resolvedBookVolume,
                    PageNumber = pGroup.Key,
                    IsDraftPreview = false,
                    DraftPageNumber = 0
                };

                foreach (var assign in pGroup)
                {
                    if (assign.BillID.HasValue && billsDict.TryGetValue(assign.BillID.Value, out var b))
                    {
                        var line = BuildDispatchLineItem(
                            b, selectedYear, selectedMonth, isFactoryJsw || b.FID == 3,
                            paymentsDict, assign.PageNumber, assign.SerialNumber,
                            assign.IsLocked, assign.IsLateBill,
                            volumeNumber: resolvedBookVolume);
                        if (line != null) pageModel.Items.Add(line);
                    }
                    else if (assign.ManualBillID.HasValue && manualBillsDict.TryGetValue(assign.ManualBillID.Value, out var mb))
                    {
                        pageModel.Items.Add(BuildManualLineItem(
                            mb, assign.PageNumber, assign.SerialNumber, assign.IsLocked, assign.IsLateBill,
                            volumeNumber: resolvedBookVolume));
                    }
                }

                if (pageModel.Items.Any())
                {
                    printVm.Pages.Add(pageModel);
                    printVm.LockedBillsCount += pageModel.Items.Count;
                }
            }

            // -----------------------------------------------------------------
            // STEP 2: BUILD TEMPORARY DRAFT PREVIEW SHEETS FOR UNASSIGNED BILLS
            // -----------------------------------------------------------------
            var unassignedItems = new List<BillRegisterLineItem>();

            if (isCanonicalVolumeForMonth)
            {
                foreach (var billId in factoryDispatchedBillIds)
                {
                    if (assignedHereBillIds.Contains(billId)) continue;
                    if (existingBillAssignmentsAnywhere.ContainsKey(billId)) continue; // Already assigned in a register book
                    if (!billsDict.TryGetValue(billId, out var b)) continue;

                    var line = BuildDispatchLineItem(
                        b, selectedYear, selectedMonth, isFactoryJsw || b.FID == 3,
                        paymentsDict, pageNumber: 0, serialNumber: 0,
                        isLocked: false, isLateBill: false,
                        volumeNumber: selectedVolume);

                    if (line != null)
                    {
                        unassignedItems.Add(line);
                    }
                }

                foreach (var mb in manualBillsDict.Values)
                {
                    if (assignedHereManualIds.Contains(mb.ManualBillID)) continue;
                    if (existingManualAssignmentsAnywhere.ContainsKey(mb.ManualBillID)) continue;

                    unassignedItems.Add(BuildManualLineItem(
                        mb, pageNumber: 0, serialNumber: 0, isLocked: false, isLateBill: false,
                        volumeNumber: selectedVolume));
                }

                unassignedItems = unassignedItems
                    .OrderBy(i => i.EarliestDispatchDate ?? i.BillDate ?? DateTime.MaxValue)
                    .ThenBy(i => i.BillDate ?? DateTime.MaxValue)
                    .ThenBy(i => i.BillNum, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(i => i.BillID)
                    .ThenBy(i => i.ManualBillID ?? 0)
                    .ToList();

                printVm.UnassignedBillsCount = unassignedItems.Count;

                if (unassignedItems.Any())
                {
                    int draftPageNumber = 1;
                    for (int i = 0; i < unassignedItems.Count; i += rowsPerPage)
                    {
                        printVm.Pages.Add(new BillRegisterPageGroup
                        {
                            RegisterVolume = selectedVolume,
                            PageNumber = draftPageNumber,
                            IsDraftPreview = true,
                            DraftPageNumber = draftPageNumber,
                            Items = unassignedItems.Skip(i).Take(rowsPerPage).ToList()
                        });
                        draftPageNumber++;
                    }
                }
            }

            // Only treat register as fully locked when a locked book exists and zero unassigned bills remain
            printVm.IsLocked = book != null && book.IsLocked && printVm.UnassignedBillsCount == 0 && printVm.Pages.Any(p => !p.IsDraftPreview);

            // Apply optional single-page filter cleanly after full deduplication
            if (page.HasValue)
            {
                var matchingPermanent = printVm.Pages.Where(p => !p.IsDraftPreview && p.PageNumber == page.Value).ToList();
                if (matchingPermanent.Any())
                {
                    printVm.Pages = matchingPermanent;
                }
                else if (!printVm.HasLockedAssignments)
                {
                    printVm.Pages = printVm.Pages.Where(p => p.IsDraftPreview && p.DraftPageNumber == page.Value).ToList();
                }
                else
                {
                    printVm.Pages = new List<BillRegisterPageGroup>();
                }
            }

            // Recalculate Page Totals for all pages (locked + draft preview)
            foreach (var pageModel in printVm.Pages)
            {
                pageModel.PageTotalQuantity = pageModel.Items.Sum(i => i.Quantity);
                pageModel.PageTotalOriginalValue = pageModel.Items.Sum(i => i.OriginalDispatchValue);
                pageModel.PageTotalFactoryDeduction = pageModel.Items.Sum(i => i.FactoryDeduction);
                pageModel.PageTotalFinalPrice = pageModel.Items.Sum(i => i.FinalPrice);
                pageModel.PageTotalGst = pageModel.Items.Sum(i => i.Gst ?? 0);
                pageModel.PageTotalFinalAmount = pageModel.Items.Sum(i => i.FinalAmount);
                pageModel.PageTotalReceivedAmount = pageModel.Items.Where(i => i.IsPaymentConfirmed).Sum(i => i.PaymentReceivedAmount ?? 0);
                pageModel.PageTotalTds = pageModel.Items.Where(i => i.IsPaymentConfirmed).Sum(i => i.Tds ?? 0);
            }

            // Grand totals
            printVm.GrandTotalBills = printVm.Pages.Sum(p => p.Items.Count);
            printVm.GrandTotalQuantity = printVm.Pages.Sum(p => p.PageTotalQuantity);
            printVm.GrandTotalOriginalValue = printVm.Pages.Sum(p => p.PageTotalOriginalValue);
            printVm.GrandTotalFactoryDeduction = printVm.Pages.Sum(p => p.PageTotalFactoryDeduction);
            printVm.GrandTotalFinalPrice = printVm.Pages.Sum(p => p.PageTotalFinalPrice);
            printVm.GrandTotalGst = printVm.Pages.Sum(p => p.PageTotalGst);
            printVm.GrandTotalFinalAmount = printVm.Pages.Sum(p => p.PageTotalFinalAmount);
            printVm.GrandTotalReceivedAmount = printVm.Pages.Sum(p => p.PageTotalReceivedAmount);
            printVm.GrandTotalTds = printVm.Pages.Sum(p => p.PageTotalTds);

            return printVm;
        }

        private static BillRegisterLineItem? BuildDispatchLineItem(
            BillTable b,
            int selectedYear,
            int selectedMonth,
            bool isJsw,
            IDictionary<int, PaymentTable> paymentsDict,
            int pageNumber,
            int serialNumber,
            bool isLocked,
            bool isLateBill,
            int volumeNumber = MainVolumeNumber)
        {
            var dispatches = b.tblDispatches?.ToList() ?? new List<TblDispatch>();
            if (!dispatches.Any())
            {
                return null;
            }

            var validRangeDispatches = dispatches
                .Where(d => d.DispatchDate.HasValue && d.DispatchDate.Value.Year >= 2000 && d.DispatchDate.Value.Year <= 2100)
                .ToList();
            DateTime? earliestDispatchDate = validRangeDispatches.Any()
                ? validRangeDispatches.Min(d => d.DispatchDate!.Value)
                : (dispatches.Any(d => d.DispatchDate.HasValue) ? dispatches.Where(d => d.DispatchDate.HasValue).Min(d => d.DispatchDate!.Value) : (DateTime?)null);

            double qty = dispatches.Sum(d => d.DispatchQuantity ?? 0);
            double origValue = dispatches.Sum(d => d.DispatchQuantity.GetValueOrDefault() * d.UnitPrice.GetValueOrDefault());
            double finalPrice;
            double deduction;

            if (isJsw)
            {
                finalPrice = origValue;
                deduction = 0;
            }
            else
            {
                finalPrice = dispatches.Sum(d =>
                {
                    double dOrig = d.DispatchQuantity.GetValueOrDefault() * d.UnitPrice.GetValueOrDefault();
                    return (d.FinalPrice.HasValue && d.FinalPrice.Value > 0) ? d.FinalPrice.Value : (d.TotalValue ?? dOrig);
                });
                deduction = origValue - finalPrice;
                if (deduction < 0) deduction = 0;
            }

            double gst = Math.Round(finalPrice * 0.18, 2);
            double finalAmount = Math.Round(finalPrice + gst, 2);

            // Payment confirmation: genuine payments show on confirmed bills
            bool isPaymentRecorded = b.PId.HasValue;
            bool isConfirmed = isPaymentRecorded;
            DateTime? payDate = null;
            double? recAmount = null;
            double? tdsAmount = null;

            if (isConfirmed)
            {
                recAmount = b.PaymentReceived;
                if (paymentsDict.TryGetValue(b.PId!.Value, out var p))
                {
                    payDate = p.PayRecDate;
                }
                tdsAmount = b.Tds ?? 0.0;
            }

            // Factory isolation: For JSW bills, GST Received Date automatically equals Bill Date
            // UltraTech (FID = 2) and Manikgarh (FID = 1) retain existing uploaded GstDate behavior
            DateTime? gstRecDate = (isJsw || b.FID == 3) ? (b.BillDate ?? b.GstDate) : b.GstDate;

            return new BillRegisterLineItem
            {
                BillID = b.BillID,
                BillNum = b.BillNum ?? "",
                BillDate = b.BillDate,
                EarliestDispatchDate = earliestDispatchDate,
                LrCount = dispatches.Count,
                Quantity = qty,
                OriginalDispatchValue = origValue,
                FactoryDeduction = deduction,
                FinalPrice = finalPrice,
                Gst = gst,
                FinalAmount = finalAmount,
                IsPaymentConfirmed = isConfirmed,
                PaymentReceivedDate = payDate,
                PaymentReceivedAmount = recAmount,
                Tds = tdsAmount,
                GstReceivedDate = gstRecDate,
                VolumeNumber = volumeNumber,
                PageNumber = pageNumber,
                SerialNumber = serialNumber,
                IsLocked = isLocked,
                IsLateBill = isLateBill,
                SpansMonths = false,
                MultiMonthNote = null,
                IsContinuationEntry = false,
                PrimaryBookId = null,
                PrimaryBookName = null,
                PrimaryVolumeNumber = null,
                PrimaryMonthName = null,
                PrimaryPageNumber = null,
                PrimarySerialNumber = null
            };
        }

        private static BillRegisterLineItem BuildManualLineItem(
            TblManualBill mb,
            int pageNumber,
            int serialNumber,
            bool isLocked,
            bool isLateBill,
            int volumeNumber = MainVolumeNumber)
        {
            var confirmedPayments = mb.Payments?.Where(p => p.IsConfirmed).ToList() ?? new List<TblManualBillPayment>();
            bool isConfirmed = confirmedPayments.Any();
            double? recAmount = isConfirmed ? (double)confirmedPayments.Sum(p => p.PaymentReceivedAmount) : (double?)null;
            double? tdsAmount = isConfirmed ? (double)confirmedPayments.Sum(p => p.TDSAmount) : (double?)null;
            DateTime? payDate = isConfirmed ? confirmedPayments.Max(p => p.PaymentReceivedDate) : (DateTime?)null;

            return new BillRegisterLineItem
            {
                BillID = 0,
                ManualBillID = mb.ManualBillID,
                BillDescription = mb.BillDescription,
                BillNum = mb.BillNum,
                BillDate = mb.BillDate,
                EarliestDispatchDate = mb.BillDate,
                LrCount = !string.IsNullOrWhiteSpace(mb.LRNumber) ? 1 : 0,
                Quantity = (double)(mb.DispatchQuantity ?? 0),
                OriginalDispatchValue = (double)mb.TaxableAmount,
                FactoryDeduction = (double)mb.Deduction,
                FinalPrice = (double)mb.FinalPrice,
                Gst = (double)mb.GstAmount,
                FinalAmount = (double)mb.ActualAmount,
                IsPaymentConfirmed = isConfirmed,
                PaymentReceivedDate = payDate,
                PaymentReceivedAmount = recAmount,
                Tds = tdsAmount,
                GstReceivedDate = (mb.FID == 3) ? mb.BillDate : null,
                VolumeNumber = volumeNumber,
                PageNumber = pageNumber,
                SerialNumber = serialNumber,
                IsLocked = isLocked,
                IsLateBill = isLateBill,
                SpansMonths = false,
                MultiMonthNote = null,
                IsContinuationEntry = false
            };
        }
    }
}

