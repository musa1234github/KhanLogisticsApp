using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using KhanLogistics.Models;
using KhanLogistics.Models.ViewModel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;
using OfficeOpenXml.Style;
using System.Drawing;

namespace KhanLogistics.Controllers
{
    public class PaymentRegisterController : Controller
    {
        private readonly TransportMgmtContext _context;

        public PaymentRegisterController(TransportMgmtContext context)
        {
            _context = context;
        }

        private sealed record BillRegisterRef(int VolumeNumber, int PageNumber, int SerialNumber);

        private void PopulateVolumeFilterViewBag(int? volume)
        {
            ViewBag.SelectedVolume = volume;
            ViewBag.Volumes = new List<SelectListItem>
            {
                new SelectListItem { Value = "", Text = "All Register Volumes", Selected = !volume.HasValue },
                new SelectListItem { Value = "1", Text = "Vol. 1 — Pre-Aug 2026 (Jan–Jul 2026)", Selected = volume == 1 },
                new SelectListItem { Value = "2", Text = "Vol. 2 — Main Register (Aug 2026 Onward)", Selected = volume == 2 }
            };
        }

        private async Task<Dictionary<int, BillRegisterRef>> LoadBillRegisterRefsAsync(IReadOnlyCollection<int> billIds)
        {
            if (billIds == null || !billIds.Any())
                return new Dictionary<int, BillRegisterRef>();

            return await _context.TblBillRegisters
                .AsNoTracking()
                .Where(r => r.BillID.HasValue && billIds.Contains(r.BillID.Value))
                .Select(r => new
                {
                    BillID = r.BillID!.Value,
                    VolumeNumber = r.Book != null ? r.Book.RegisterVolume : 2,
                    r.PageNumber,
                    r.SerialNumber
                })
                .ToDictionaryAsync(
                    x => x.BillID,
                    x => new BillRegisterRef(x.VolumeNumber, x.PageNumber, x.SerialNumber));
        }

        private async Task<Dictionary<int, BillRegisterRef>> LoadManualBillRegisterRefsAsync(IReadOnlyCollection<int> manualBillIds)
        {
            if (manualBillIds == null || !manualBillIds.Any())
                return new Dictionary<int, BillRegisterRef>();

            return await _context.TblBillRegisters
                .AsNoTracking()
                .Where(r => r.ManualBillID.HasValue && manualBillIds.Contains(r.ManualBillID.Value))
                .Select(r => new
                {
                    ManualBillID = r.ManualBillID!.Value,
                    VolumeNumber = r.Book != null ? r.Book.RegisterVolume : 2,
                    r.PageNumber,
                    r.SerialNumber
                })
                .ToDictionaryAsync(
                    x => x.ManualBillID,
                    x => new BillRegisterRef(x.VolumeNumber, x.PageNumber, x.SerialNumber));
        }

        private static bool MatchesVolumeFilter(int? selectedVolume, BillTable bill, BillRegisterRef? regRef)
        {
            if (!selectedVolume.HasValue) return true;
            if (regRef != null) return regRef.VolumeNumber == selectedVolume.Value;
            if (!bill.BillDate.HasValue) return false;

            int y = bill.BillDate.Value.Year;
            int m = bill.BillDate.Value.Month;
            if (selectedVolume.Value == 1) return y == 2026 && m >= 1 && m <= 7;
            if (selectedVolume.Value == 2) return y > 2026 || (y == 2026 && m >= 8);
            return false;
        }

        private static bool MatchesManualVolumeFilter(int? selectedVolume, TblManualBill bill, BillRegisterRef? regRef)
        {
            if (!selectedVolume.HasValue) return true;
            if (regRef != null) return regRef.VolumeNumber == selectedVolume.Value;

            int y = bill.BillDate.Year;
            int m = bill.BillDate.Month;
            if (selectedVolume.Value == 1) return y == 2026 && m >= 1 && m <= 7;
            if (selectedVolume.Value == 2) return y > 2026 || (y == 2026 && m >= 8);
            return false;
        }

        private static string FormatLineRegisterRef(BillRegisterRef? regRef)
            => regRef == null
                ? "Pending"
                : $"Page {regRef.PageNumber}";

        private static string FormatAdvicePhysicalPages(IEnumerable<BillRegisterRef> refs, bool hasPending)
        {
            var list = refs.ToList();
            if (!list.Any()) return "Pending";

            var distinctPages = list
                .Select(r => r.PageNumber)
                .Where(p => p > 0)
                .Distinct()
                .OrderBy(p => p)
                .Select(p => $"Page {p}")
                .ToList();

            if (!distinctPages.Any()) return "Pending";

            string combined = string.Join(", ", distinctPages);
            if (hasPending) combined += " (Partial Pending)";
            return combined;
        }

        private async Task<List<PaymentRegisterLineItem>> LoadPaymentRegisterItemsAsync(
            DateTime effectiveStart, DateTime effectiveEnd, int? fid, int? volume)
        {
            var query = _context.BillTables
                .Where(b => (fid == null || b.FID == fid) && _context.PaymentTables
                    .Any(p => p.PId == b.PId && p.PayRecDate >= effectiveStart && p.PayRecDate <= effectiveEnd));

            var bills = await query
                .OrderByDescending(b => b.BillDate)
                .ThenBy(b => b.BillNum)
                .Take(3000)
                .AsNoTracking()
                .ToListAsync();

            var manualPayments = await _context.TblManualBillPayments
                .Include(p => p.ManualBill)
                .Where(p => p.PId.HasValue && p.IsConfirmed && p.ManualBill != null && p.ManualBill.IsActive &&
                            (fid == null || p.ManualBill.FID == fid) &&
                            _context.PaymentTables.Any(pt => pt.PId == p.PId && pt.PayRecDate >= effectiveStart && pt.PayRecDate <= effectiveEnd))
                .OrderByDescending(p => p.ManualBill!.BillDate)
                .ThenBy(p => p.ManualBill!.BillNum)
                .Take(3000)
                .AsNoTracking()
                .ToListAsync();

            if (!bills.Any() && !manualPayments.Any())
            {
                return new List<PaymentRegisterLineItem>();
            }

            var billIds = bills.Select(b => b.BillID).ToList();
            var registerDict = await LoadBillRegisterRefsAsync(billIds);

            var manualBillIds = manualPayments.Select(p => p.ManualBillID).Distinct().ToList();
            var manualRegisterDict = await LoadManualBillRegisterRefsAsync(manualBillIds);

            if (volume.HasValue)
            {
                bills = bills
                    .Where(b => MatchesVolumeFilter(volume, b, registerDict.TryGetValue(b.BillID, out var rr) ? rr : null))
                    .ToList();

                manualPayments = manualPayments
                    .Where(p => MatchesManualVolumeFilter(volume, p.ManualBill!, manualRegisterDict.TryGetValue(p.ManualBillID, out var mr) ? mr : null))
                    .ToList();
            }

            var ordPIds = bills.Where(b => b.PId.HasValue).Select(b => b.PId!.Value);
            var manPIds = manualPayments.Where(p => p.PId.HasValue).Select(p => p.PId!.Value);
            var pIds = ordPIds.Union(manPIds).Distinct().ToList();

            var paymentsDict = await _context.PaymentTables
                .Where(p => pIds.Contains(p.PId))
                .AsNoTracking()
                .ToDictionaryAsync(p => p.PId, p => p);

            var factoriesDict = await _context.TblFactories
                .AsNoTracking()
                .ToDictionaryAsync(f => f.FID, f => f.FactoryName);

            var items = new List<PaymentRegisterLineItem>();

            foreach (var b in bills)
            {
                registerDict.TryGetValue(b.BillID, out var regRef);
                string pageDisplay = FormatLineRegisterRef(regRef);

                double deduction = 0;
                DateTime? payDate = null;
                if (b.PId.HasValue && paymentsDict.TryGetValue(b.PId.Value, out var pay))
                {
                    deduction = pay.Shortage ?? 0;
                    payDate = pay.PayRecDate;
                }

                string factName = (b.FID.HasValue && factoriesDict.TryGetValue(b.FID.Value, out var fn)) ? fn : "";

                items.Add(new PaymentRegisterLineItem
                {
                    BillID = b.BillID,
                    BillNum = b.BillNum ?? "",
                    PageNumber = pageDisplay,
                    VolumeNumber = regRef?.VolumeNumber,
                    PhysicalPageNumber = regRef?.PageNumber,
                    SerialNumber = regRef?.SerialNumber,
                    Amount = b.ActualAmount ?? 0,
                    Received = b.PaymentReceived ?? 0,
                    Tds = b.Tds ?? 0,
                    Gst = b.Gst ?? 0,
                    Deduction = deduction,
                    FactoryName = factName,
                    PaymentDate = payDate
                });
            }

            foreach (var mp in manualPayments)
            {
                var mb = mp.ManualBill!;
                manualRegisterDict.TryGetValue(mb.ManualBillID, out var regRef);
                string pageDisplay = FormatLineRegisterRef(regRef);

                double deduction = (double)mp.ShortageDeduction;
                DateTime? payDate = mp.PaymentReceivedDate;
                if (mp.PId.HasValue && paymentsDict.TryGetValue(mp.PId.Value, out var pay))
                {
                    if (deduction == 0 && pay.Shortage.HasValue && pay.Shortage.Value > 0)
                    {
                        deduction = pay.Shortage.Value;
                    }
                    payDate ??= pay.PayRecDate;
                }

                string factName = factoriesDict.TryGetValue(mb.FID, out var fn) ? fn : "";

                items.Add(new PaymentRegisterLineItem
                {
                    BillID = 0,
                    ManualBillID = mb.ManualBillID,
                    BillNum = mb.BillNum ?? "",
                    PageNumber = pageDisplay,
                    VolumeNumber = regRef?.VolumeNumber,
                    PhysicalPageNumber = regRef?.PageNumber,
                    SerialNumber = regRef?.SerialNumber,
                    Amount = (double)mb.ActualAmount,
                    Received = (double)mp.PaymentReceivedAmount,
                    Tds = (double)mp.TDSAmount,
                    Gst = (double)mb.GstAmount,
                    Deduction = deduction,
                    FactoryName = factName,
                    PaymentDate = payDate
                });
            }

            return items.OrderByDescending(i => i.PaymentDate).ThenBy(i => i.BillNum).ToList();
        }

        // =========================================================================
        // 1. PAYMENT DETAILS REGISTER (STRICT READ-ONLY - ZERO WRITES)
        // =========================================================================
        [Route("PaymentRegister")]
        [Route("PaymentRegister/Index")]
        [HttpGet]
        public async Task<IActionResult> Index(DateTime? startDate, DateTime? endDate, int? fid, int? volume = null)
        {
            // Default to current calendar month window if no dates are supplied
            var now = DateTime.Now;
            DateTime effectiveStart = startDate ?? (endDate.HasValue ? new DateTime(endDate.Value.Year, endDate.Value.Month, 1) : new DateTime(now.Year, now.Month, 1));
            DateTime effectiveEnd = endDate ?? effectiveStart.AddMonths(1).AddDays(-1);

            // Populate factories & volume dropdowns
            ViewBag.Factories = await _context.TblFactories
                .Select(f => new SelectListItem { Value = f.FID.ToString(), Text = f.FactoryName, Selected = (fid.HasValue && f.FID == fid.Value) })
                .ToListAsync();

            ViewBag.StartDate = effectiveStart.ToString("yyyy-MM-dd");
            ViewBag.EndDate = effectiveEnd.ToString("yyyy-MM-dd");
            ViewBag.SelectedFID = fid;
            PopulateVolumeFilterViewBag(volume);

            var model = new PaymentRegisterVm
            {
                StartDate = effectiveStart,
                EndDate = effectiveEnd,
                FID = fid,
                SelectedVolume = volume
            };

            if (fid.HasValue)
            {
                var factory = await _context.TblFactories.FindAsync(fid.Value);
                if (factory != null) model.FactoryName = factory.FactoryName;
            }

            model.Items = await LoadPaymentRegisterItemsAsync(effectiveStart, effectiveEnd, fid, volume);

            // Calculate Totals
            model.TotalAmount = model.Items.Sum(i => i.Amount);
            model.TotalReceived = model.Items.Sum(i => i.Received);
            model.TotalTds = model.Items.Sum(i => i.Tds);
            model.TotalGst = model.Items.Sum(i => i.Gst);
            model.TotalDeduction = model.Items.Sum(i => i.Deduction);

            return View(model);
        }

        // =========================================================================
        // 2. EXCEL EXPORT (AUTOMATIC PAGE COLUMN INCLUDED - ZERO MANUAL ENTRY)
        // =========================================================================
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(DateTime? startDate, DateTime? endDate, int? fid, int? volume = null)
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            var now = DateTime.Now;
            DateTime effectiveStart = startDate ?? (endDate.HasValue ? new DateTime(endDate.Value.Year, endDate.Value.Month, 1) : new DateTime(now.Year, now.Month, 1));
            DateTime effectiveEnd = endDate ?? effectiveStart.AddMonths(1).AddDays(-1);

            string factoryName = "ALL FACTORIES";
            if (fid.HasValue)
            {
                var factory = await _context.TblFactories.FindAsync(fid.Value);
                if (factory != null) factoryName = factory.FactoryName;
            }

            var items = await LoadPaymentRegisterItemsAsync(effectiveStart, effectiveEnd, fid, volume);

            using var package = new ExcelPackage();
            var ws = package.Workbook.Worksheets.Add("Payment Details Register");

            // Header banner (Reference Image 2 format)
            string reportDate = DateTime.Now.ToString("dd-MM-yyyy");
            string volBanner = volume == 1 ? " [VOL. 1: JAN–JUL 2026]" : (volume == 2 ? " [VOL. 2: AUG 2026+]" : "");
            ws.Cells["A1:G1"].Merge = true;
            ws.Cells["A1"].Value = $"{factoryName.ToUpper()} PAYMENT REPORT {reportDate}{volBanner}";
            ws.Cells["A1"].Style.Font.Bold = true;
            ws.Cells["A1"].Style.Font.Size = 14;
            ws.Cells["A1"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
            ws.Cells["A1"].Style.Fill.PatternType = ExcelFillStyle.Solid;
            ws.Cells["A1"].Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightSteelBlue);

            // Column Headers
            string[] headers = { "BILL", "REGISTER PAGE", "AMOUNT", "RECEIVED", "TDS", "GST", "DEDUCTION" };
            for (int col = 0; col < headers.Length; col++)
            {
                var cell = ws.Cells[3, col + 1];
                cell.Value = headers[col];
                cell.Style.Font.Bold = true;
                cell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                cell.Style.Border.BorderAround(ExcelBorderStyle.Thin);
                cell.Style.Fill.PatternType = ExcelFillStyle.Solid;
                cell.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
            }

            int row = 4;
            double sumAmount = 0, sumReceived = 0, sumTds = 0, sumGst = 0, sumDed = 0;

            foreach (var item in items)
            {
                sumAmount += item.Amount;
                sumReceived += item.Received;
                sumTds += item.Tds;
                sumGst += item.Gst;
                sumDed += item.Deduction;

                ws.Cells[row, 1].Value = item.BillNum;
                ws.Cells[row, 2].Value = item.PageNumber;
                ws.Cells[row, 3].Value = item.Amount;
                ws.Cells[row, 4].Value = item.Received;
                ws.Cells[row, 5].Value = item.Tds;
                ws.Cells[row, 6].Value = item.Gst;
                ws.Cells[row, 7].Value = item.Deduction;

                ws.Cells[row, 2].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                for (int c = 3; c <= 7; c++)
                {
                    ws.Cells[row, c].Style.Numberformat.Format = "#,##0.00";
                }
                for (int c = 1; c <= 7; c++)
                {
                    ws.Cells[row, c].Style.Border.BorderAround(ExcelBorderStyle.Thin);
                }
                row++;
            }

            // Total Row
            ws.Cells[row, 1].Value = "TOTAL";
            ws.Cells[row, 1, row, 2].Merge = true;
            ws.Cells[row, 1].Style.Font.Bold = true;
            ws.Cells[row, 3].Value = sumAmount;
            ws.Cells[row, 4].Value = sumReceived;
            ws.Cells[row, 5].Value = sumTds;
            ws.Cells[row, 6].Value = sumGst;
            ws.Cells[row, 7].Value = sumDed;

            for (int c = 1; c <= 7; c++)
            {
                ws.Cells[row, c].Style.Font.Bold = true;
                ws.Cells[row, c].Style.Border.BorderAround(ExcelBorderStyle.Medium);
                ws.Cells[row, c].Style.Fill.PatternType = ExcelFillStyle.Solid;
                ws.Cells[row, c].Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightYellow);
                if (c >= 3) ws.Cells[row, c].Style.Numberformat.Format = "#,##0.00";
            }

            row += 2;

            // Summary Box (Reference Image 2 formulas)
            double afterTds = sumAmount - sumTds;
            double afterGst = sumAmount - sumTds - sumGst;
            double afterDed = sumAmount - sumTds - sumGst - sumDed;

            void AddSummaryRow(string label, double val)
            {
                ws.Cells[row, 4, row, 5].Merge = true;
                ws.Cells[row, 4].Value = label;
                ws.Cells[row, 4].Style.Font.Bold = true;
                ws.Cells[row, 6].Value = val;
                ws.Cells[row, 6].Style.Font.Bold = true;
                ws.Cells[row, 6].Style.Numberformat.Format = "#,##0.00";
                ws.Cells[row, 4, row, 6].Style.Border.BorderAround(ExcelBorderStyle.Thin);
                row++;
            }

            AddSummaryRow("AFTER TDS", afterTds);
            AddSummaryRow("AFTER GST", afterGst);
            AddSummaryRow("AFTER DED", afterDed);

            ws.Cells.AutoFitColumns();

            var stream = new MemoryStream(package.GetAsByteArray());
            string fileName = $"Payment_Details_Register_{factoryName}_{reportDate}.xlsx";
            return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        // =========================================================================
        // 3. PAYMENT ADVICE LIST VIEW (ONE ADVICE PER ROW - NEVER COMBINED)
        // =========================================================================
        private static (DateTime EffectiveStart, DateTime EffectiveEnd) ResolveAdviceDateRange(DateTime? startDate, DateTime? endDate)
        {
            var now = DateTime.Now;
            DateTime effectiveStart = startDate ?? (endDate.HasValue ? new DateTime(endDate.Value.Year, endDate.Value.Month, 1) : new DateTime(now.Year, now.Month, 1));
            DateTime effectiveEnd = endDate ?? effectiveStart.AddMonths(1).AddDays(-1);
            return (effectiveStart, effectiveEnd);
        }

        private async Task<List<int>> LoadMatchingAdvicePIdsAsync(DateTime effectiveStart, DateTime effectiveEnd, int? fid)
        {
            var ordPIds = await _context.BillTables
                .Where(b => b.PId.HasValue && (fid == null || b.FID == fid) &&
                            _context.PaymentTables.Any(p => p.PId == b.PId && p.PayRecDate >= effectiveStart && p.PayRecDate <= effectiveEnd))
                .Select(b => b.PId!.Value)
                .Distinct()
                .ToListAsync();

            var manPIds = await _context.TblManualBillPayments
                .Where(p => p.PId.HasValue && p.IsConfirmed && p.ManualBill != null && p.ManualBill.IsActive &&
                            (fid == null || p.ManualBill.FID == fid) &&
                            _context.PaymentTables.Any(pt => pt.PId == p.PId && pt.PayRecDate >= effectiveStart && pt.PayRecDate <= effectiveEnd))
                .Select(p => p.PId!.Value)
                .Distinct()
                .ToListAsync();

            return ordPIds.Union(manPIds).Distinct().ToList();
        }

        [HttpGet]
        public async Task<IActionResult> Advices(DateTime? startDate, DateTime? endDate, int? fid, int? volume = null)
        {
            var (effectiveStart, effectiveEnd) = ResolveAdviceDateRange(startDate, endDate);

            ViewBag.Factories = await _context.TblFactories
                .Select(f => new SelectListItem { Value = f.FID.ToString(), Text = f.FactoryName, Selected = (fid.HasValue && f.FID == fid.Value) })
                .ToListAsync();

            ViewBag.StartDate = effectiveStart.ToString("yyyy-MM-dd");
            ViewBag.EndDate = effectiveEnd.ToString("yyyy-MM-dd");
            ViewBag.SelectedFID = fid;
            PopulateVolumeFilterViewBag(volume);

            var model = new PaymentAdviceListVm
            {
                StartDate = effectiveStart,
                EndDate = effectiveEnd,
                FID = fid,
                SelectedVolume = volume
            };

            if (fid.HasValue)
            {
                var factory = await _context.TblFactories.FindAsync(fid.Value);
                if (factory != null) model.FactoryName = factory.FactoryName;
            }

            var pIds = await LoadMatchingAdvicePIdsAsync(effectiveStart, effectiveEnd, fid);
            if (!pIds.Any())
            {
                return View(model);
            }

            var adviceDetails = await GetAdviceDetailsBatchAsync(pIds, volume);
            if (!adviceDetails.Any())
            {
                return View(model);
            }

            model.Advices = adviceDetails.Select(d => new PaymentAdviceSummaryItem
            {
                PId = d.PId,
                AdviceReference = d.AdviceReference,
                PaymentDate = d.PaymentDate,
                FID = d.FID,
                FactoryName = d.FactoryName,
                PhysicalPages = d.PhysicalPages,
                TotalBills = d.Items.Count,
                TotalAmount = d.TotalAmount,
                TotalReceived = d.TotalReceived,
                TotalTds = d.TotalTds,
                TotalGst = d.TotalGst,
                TotalDeduction = d.TotalDeduction
            })
            .OrderByDescending(a => a.PaymentDate)
            .ThenBy(a => a.AdviceReference)
            .ToList();

            return View(model);
        }

        // =========================================================================
        // 4. INDIVIDUAL PAYMENT ADVICE PREVIEW
        // =========================================================================
        [HttpGet]
        public async Task<IActionResult> AdvicePreview(int id, int? volume = null)
        {
            var detail = await GetAdviceDetailAsync(id, volume);
            if (detail == null)
            {
                return NotFound($"Payment Advice ID {id} not found.");
            }

            return View(detail);
        }

        // =========================================================================
        // 5. EXCEL EXPORT: ALL MATCHING PAYMENT ADVICES (SEPARATE WORKSHEETS)
        // =========================================================================
        [HttpGet]
        public async Task<IActionResult> ExportAdvicesToExcel(DateTime? startDate, DateTime? endDate, int? fid, int? volume = null)
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            var (effectiveStart, effectiveEnd) = ResolveAdviceDateRange(startDate, endDate);
            var pIds = await LoadMatchingAdvicePIdsAsync(effectiveStart, effectiveEnd, fid);

            if (!pIds.Any())
            {
                TempData["ErrorMessage"] = "No payment advice records found for the selected filter.";
                return RedirectToAction(nameof(Advices), new { startDate, endDate, fid, volume });
            }

            // Load all advice details via high-performance batch query (O(1) database queries)
            var adviceDetails = await GetAdviceDetailsBatchAsync(pIds, volume);
            if (!adviceDetails.Any())
            {
                TempData["ErrorMessage"] = "No payment advice records found for the selected filter.";
                return RedirectToAction(nameof(Advices), new { startDate, endDate, fid, volume });
            }

            // Order chronologically by PaymentDate, then AdviceReference
            adviceDetails = adviceDetails
                .OrderBy(a => a.PaymentDate)
                .ThenBy(a => a.AdviceReference)
                .ToList();

            using var package = new ExcelPackage();

            // -------------------------------------------------------------
            // SHEET 1: ADVICE SUMMARY
            // -------------------------------------------------------------
            var wsSummary = package.Workbook.Worksheets.Add("Advice Summary");

            // Title Banner
            wsSummary.Cells["A1:K1"].Merge = true;
            wsSummary.Cells["A1"].Value = "KHAN LOGISTICS – PAYMENT ADVICES SUMMARY";
            wsSummary.Cells["A1"].Style.Font.Bold = true;
            wsSummary.Cells["A1"].Style.Font.Size = 13;
            wsSummary.Cells["A1"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
            wsSummary.Cells["A1"].Style.Fill.PatternType = ExcelFillStyle.Solid;
            wsSummary.Cells["A1"].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(33, 37, 41));
            wsSummary.Cells["A1"].Style.Font.Color.SetColor(Color.White);
            wsSummary.Row(1).Height = 26;

            // Subtitle
            string factTitle = fid.HasValue ? adviceDetails.FirstOrDefault()?.FactoryName ?? "FACTORY" : "ALL FACTORIES";
            string dateRangeStr = (startDate.HasValue && endDate.HasValue) 
                ? $"{startDate:dd-MM-yyyy} to {endDate:dd-MM-yyyy}" 
                : "ALL DATES";
            string volumeTitle = volume switch
            {
                1 => "Vol. 1 (Jan–Jul 2026)",
                2 => "Vol. 2 (Aug 2026+)",
                _ => "All Volumes"
            };
            wsSummary.Cells["A2:K2"].Merge = true;
            wsSummary.Cells["A2"].Value = $"PERIOD: {dateRangeStr}   |   FACTORY: {factTitle.ToUpper()}   |   VOLUME: {volumeTitle.ToUpper()}   |   TOTAL ADVICES: {adviceDetails.Count}";
            wsSummary.Cells["A2"].Style.Font.Bold = true;
            wsSummary.Cells["A2"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
            wsSummary.Cells["A2"].Style.Fill.PatternType = ExcelFillStyle.Solid;
            wsSummary.Cells["A2"].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(233, 236, 239));
            wsSummary.Row(2).Height = 20;

            // Summary Table Headers
            string[] sumHeaders = {
                "DATE", "FACTORY", "ADVICE REFERENCE", "REGISTER PAGE", 
                "TOTAL BILLS", "GROSS AMOUNT", "PAYMENT RECEIVED", "TDS", "GST", "DEDUCTIONS", "NET RECEIVED"
            };

            for (int c = 0; c < sumHeaders.Length; c++)
            {
                var cell = wsSummary.Cells[4, c + 1];
                cell.Value = sumHeaders[c];
                cell.Style.Font.Bold = true;
                cell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                cell.Style.Fill.PatternType = ExcelFillStyle.Solid;
                cell.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(220, 225, 230));
                cell.Style.Border.BorderAround(ExcelBorderStyle.Thin);
            }
            wsSummary.Row(4).Height = 22;

            int sumRow = 5;
            foreach (var adv in adviceDetails)
            {
                wsSummary.Cells[sumRow, 1].Value = adv.PaymentDateDisplay;
                wsSummary.Cells[sumRow, 2].Value = adv.FactoryName;
                wsSummary.Cells[sumRow, 3].Value = adv.AdviceReference;
                wsSummary.Cells[sumRow, 4].Value = adv.PhysicalPages;
                wsSummary.Cells[sumRow, 5].Value = adv.Items.Count;
                wsSummary.Cells[sumRow, 6].Value = adv.TotalAmount;
                wsSummary.Cells[sumRow, 7].Value = adv.TotalReceived;
                wsSummary.Cells[sumRow, 8].Value = adv.TotalTds;
                wsSummary.Cells[sumRow, 9].Value = adv.TotalGst;
                wsSummary.Cells[sumRow, 10].Value = adv.TotalDeduction;
                wsSummary.Cells[sumRow, 11].Value = adv.AfterDed;

                wsSummary.Cells[sumRow, 1].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                wsSummary.Cells[sumRow, 2].Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
                wsSummary.Cells[sumRow, 3].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                wsSummary.Cells[sumRow, 4].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                wsSummary.Cells[sumRow, 5].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                for (int c = 6; c <= 11; c++)
                {
                    wsSummary.Cells[sumRow, c].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    wsSummary.Cells[sumRow, c].Style.Numberformat.Format = "#,##0.00";
                }
                for (int c = 1; c <= 11; c++)
                {
                    wsSummary.Cells[sumRow, c].Style.Border.BorderAround(ExcelBorderStyle.Thin);
                }
                sumRow++;
            }

            // Summary Grand Total Row
            wsSummary.Cells[sumRow, 1, sumRow, 4].Merge = true;
            wsSummary.Cells[sumRow, 1].Value = $"GRAND TOTAL ({adviceDetails.Count} ADVICES):";
            wsSummary.Cells[sumRow, 1].Style.Font.Bold = true;
            wsSummary.Cells[sumRow, 1].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;

            wsSummary.Cells[sumRow, 5].Value = adviceDetails.Sum(a => a.Items.Count);
            wsSummary.Cells[sumRow, 5].Style.Font.Bold = true;
            wsSummary.Cells[sumRow, 5].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

            wsSummary.Cells[sumRow, 6].Value = adviceDetails.Sum(a => a.TotalAmount);
            wsSummary.Cells[sumRow, 7].Value = adviceDetails.Sum(a => a.TotalReceived);
            wsSummary.Cells[sumRow, 8].Value = adviceDetails.Sum(a => a.TotalTds);
            wsSummary.Cells[sumRow, 9].Value = adviceDetails.Sum(a => a.TotalGst);
            wsSummary.Cells[sumRow, 10].Value = adviceDetails.Sum(a => a.TotalDeduction);
            wsSummary.Cells[sumRow, 11].Value = adviceDetails.Sum(a => a.AfterDed);

            for (int c = 6; c <= 11; c++)
            {
                wsSummary.Cells[sumRow, c].Style.Font.Bold = true;
                wsSummary.Cells[sumRow, c].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                wsSummary.Cells[sumRow, c].Style.Numberformat.Format = "#,##0.00";
            }
            for (int c = 1; c <= 11; c++)
            {
                wsSummary.Cells[sumRow, c].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                wsSummary.Cells[sumRow, c].Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                wsSummary.Cells[sumRow, c].Style.Fill.PatternType = ExcelFillStyle.Solid;
                wsSummary.Cells[sumRow, c].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(241, 243, 245));
            }
            wsSummary.Cells.AutoFitColumns();

            // -------------------------------------------------------------
            // SUBSEQUENT SHEETS: INDIVIDUAL PAYMENT ADVICES (ONE PER ADVICE)
            // -------------------------------------------------------------
            var usedSheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Advice Summary" };

            foreach (var adv in adviceDetails)
            {
                // Formulate a safe, unique sheet name <= 31 chars
                string cleanRef = adv.AdviceReference.Replace("-", "").Replace("_", "").Replace(" ", "");
                if (cleanRef.Length > 20) cleanRef = cleanRef.Substring(cleanRef.Length - 20);
                string sheetName = $"Adv_{cleanRef}";
                if (sheetName.Length > 31) sheetName = sheetName.Substring(0, 31);

                int counter = 1;
                string baseName = sheetName;
                while (usedSheetNames.Contains(sheetName))
                {
                    sheetName = $"{baseName}_{counter++}";
                    if (sheetName.Length > 31) sheetName = sheetName.Substring(0, 28) + $"_{counter}";
                }
                usedSheetNames.Add(sheetName);

                var wsAdv = package.Workbook.Worksheets.Add(sheetName);

                // Row 1: Title Banner
                wsAdv.Cells["A1:G1"].Merge = true;
                wsAdv.Cells["A1"].Value = $"{adv.FactoryName.ToUpper()} PAYMENT REPORT {adv.PaymentDateDisplay}";
                wsAdv.Cells["A1"].Style.Font.Bold = true;
                wsAdv.Cells["A1"].Style.Font.Size = 12;
                wsAdv.Cells["A1"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                wsAdv.Cells["A1"].Style.Fill.PatternType = ExcelFillStyle.Solid;
                wsAdv.Cells["A1"].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(13, 110, 253));
                wsAdv.Cells["A1"].Style.Font.Color.SetColor(Color.White);
                wsAdv.Row(1).Height = 26;

                // Row 2: Subtitle (Advice Ref & Physical Register Reference)
                wsAdv.Cells["A2:G2"].Merge = true;
                wsAdv.Cells["A2"].Value = $"ADVICE REF: {adv.AdviceReference}   |   DATE: {adv.PaymentDateDisplay}   |   REGISTER PAGE: {adv.PhysicalPages}";
                wsAdv.Cells["A2"].Style.Font.Bold = true;
                wsAdv.Cells["A2"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                wsAdv.Cells["A2"].Style.Fill.PatternType = ExcelFillStyle.Solid;
                wsAdv.Cells["A2"].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(233, 236, 239));
                wsAdv.Row(2).Height = 20;

                // Row 4: Column Headers (Exact Reference Spreadsheet Columns with Register Page)
                string[] advHeaders = { "BILL", "REGISTER PAGE", "AMOUNT", "RECEIVED", "TDS", "GST", "DEDUCTION" };
                for (int c = 0; c < advHeaders.Length; c++)
                {
                    var cell = wsAdv.Cells[4, c + 1];
                    cell.Value = advHeaders[c];
                    cell.Style.Font.Bold = true;
                    cell.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    cell.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    cell.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(220, 225, 230));
                    cell.Style.Border.BorderAround(ExcelBorderStyle.Thin);
                }
                wsAdv.Row(4).Height = 22;

                // Rows 5 to N: Data items
                int itemRow = 5;
                foreach (var itm in adv.Items)
                {
                    wsAdv.Cells[itemRow, 1].Value = itm.BillNum;
                    wsAdv.Cells[itemRow, 2].Value = itm.PageNumber;
                    wsAdv.Cells[itemRow, 3].Value = itm.Amount;
                    wsAdv.Cells[itemRow, 4].Value = itm.Received;
                    wsAdv.Cells[itemRow, 5].Value = itm.Tds;
                    wsAdv.Cells[itemRow, 6].Value = itm.Gst;
                    wsAdv.Cells[itemRow, 7].Value = itm.Deduction;

                    wsAdv.Cells[itemRow, 1].Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
                    wsAdv.Cells[itemRow, 2].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                    for (int c = 3; c <= 7; c++)
                    {
                        wsAdv.Cells[itemRow, c].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                        wsAdv.Cells[itemRow, c].Style.Numberformat.Format = "#,##0.00";
                    }
                    for (int c = 1; c <= 7; c++)
                    {
                        wsAdv.Cells[itemRow, c].Style.Border.BorderAround(ExcelBorderStyle.Thin);
                    }
                    itemRow++;
                }

                // Total Row
                wsAdv.Cells[itemRow, 1].Value = "TOTAL";
                wsAdv.Cells[itemRow, 1, itemRow, 2].Merge = true;
                wsAdv.Cells[itemRow, 1].Style.Font.Bold = true;
                wsAdv.Cells[itemRow, 1].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;

                wsAdv.Cells[itemRow, 3].Value = adv.TotalAmount;
                wsAdv.Cells[itemRow, 4].Value = adv.TotalReceived;
                wsAdv.Cells[itemRow, 5].Value = adv.TotalTds;
                wsAdv.Cells[itemRow, 6].Value = adv.TotalGst;
                wsAdv.Cells[itemRow, 7].Value = adv.TotalDeduction;

                for (int c = 3; c <= 7; c++)
                {
                    wsAdv.Cells[itemRow, c].Style.Font.Bold = true;
                    wsAdv.Cells[itemRow, c].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    wsAdv.Cells[itemRow, c].Style.Numberformat.Format = "#,##0.00";
                }
                for (int c = 1; c <= 7; c++)
                {
                    wsAdv.Cells[itemRow, c].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    wsAdv.Cells[itemRow, c].Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                    wsAdv.Cells[itemRow, c].Style.Fill.PatternType = ExcelFillStyle.Solid;
                    wsAdv.Cells[itemRow, c].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(241, 243, 245));
                }
                itemRow += 2;

                // Summary Footers (AFTER TDS, AFTER GST, AFTER DED)
                void AddAdviceSummary(string label, double val)
                {
                    wsAdv.Cells[itemRow, 3, itemRow, 4].Merge = true;
                    wsAdv.Cells[itemRow, 3].Value = label;
                    wsAdv.Cells[itemRow, 3].Style.Font.Bold = true;
                    wsAdv.Cells[itemRow, 5].Value = val;
                    wsAdv.Cells[itemRow, 5].Style.Font.Bold = true;
                    wsAdv.Cells[itemRow, 5].Style.Numberformat.Format = "#,##0.00";
                    wsAdv.Cells[itemRow, 5].Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    wsAdv.Cells[itemRow, 3, itemRow, 5].Style.Border.BorderAround(ExcelBorderStyle.Thin);
                    itemRow++;
                }

                AddAdviceSummary("AFTER TDS", adv.AfterTds);
                AddAdviceSummary("AFTER GST", adv.AfterGst);
                AddAdviceSummary("AFTER DED", adv.AfterDed);

                wsAdv.Cells.AutoFitColumns();
                if (wsAdv.Column(1).Width < 16) wsAdv.Column(1).Width = 16;
                if (wsAdv.Column(2).Width < 22) wsAdv.Column(2).Width = 22;
            }

            var fileBytes = package.GetAsByteArray();
            string cleanFact = fid.HasValue ? factTitle.Replace(" ", "_") : "ALL_FACTORIES";
            string exportFileName = $"Payment_Advices_{cleanFact}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";

            return File(fileBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", exportFileName);
        }

        // =========================================================================
        // 6. BULK PRINT: ALL MATCHING INDIVIDUAL PAYMENT ADVICES IN ONE PRINT RUN
        // =========================================================================
        [HttpGet]
        public async Task<IActionResult> PrintAllAdvices(DateTime? startDate, DateTime? endDate, int? fid, int? volume = null)
        {
            var (effectiveStart, effectiveEnd) = ResolveAdviceDateRange(startDate, endDate);
            var pIds = await LoadMatchingAdvicePIdsAsync(effectiveStart, effectiveEnd, fid);

            var model = new PaymentAdviceBulkPrintVm
            {
                StartDate = effectiveStart,
                EndDate = effectiveEnd,
                FID = fid,
                SelectedVolume = volume
            };

            if (fid.HasValue)
            {
                var factory = await _context.TblFactories.FindAsync(fid.Value);
                if (factory != null) model.FactoryName = factory.FactoryName;
            }

            ViewBag.StartDate = effectiveStart.ToString("yyyy-MM-dd");
            ViewBag.EndDate = effectiveEnd.ToString("yyyy-MM-dd");
            ViewBag.SelectedFID = fid;
            PopulateVolumeFilterViewBag(volume);

            if (!pIds.Any())
            {
                TempData["ErrorMessage"] = "No payment advice records found for the selected filter.";
                return RedirectToAction(nameof(Advices), new { startDate, endDate, fid, volume });
            }

            // High performance batch loading of all matching advice details (avoids N+1 queries)
            var adviceDetails = await GetAdviceDetailsBatchAsync(pIds, volume);
            if (!adviceDetails.Any())
            {
                TempData["ErrorMessage"] = "No payment advice records found for the selected filter.";
                return RedirectToAction(nameof(Advices), new { startDate, endDate, fid, volume });
            }

            // Order chronologically by PaymentDate, then AdviceReference
            model.Advices = adviceDetails
                .OrderBy(a => a.PaymentDate)
                .ThenBy(a => a.AdviceReference)
                .ToList();

            return View(model);
        }

        // =========================================================================
        // 7. HELPER: GET PAYMENT ADVICE DETAIL BY PID
        // =========================================================================
        private async Task<PaymentAdviceDetailVm?> GetAdviceDetailAsync(int pid, int? volume = null)
        {
            var list = await GetAdviceDetailsBatchAsync(new List<int> { pid }, volume);
            return list.FirstOrDefault();
        }

        // =========================================================================
        // 8. HELPER: HIGH PERFORMANCE BATCH LOADER FOR PAYMENT ADVICES
        // =========================================================================
        private async Task<List<PaymentAdviceDetailVm>> GetAdviceDetailsBatchAsync(List<int> pIds, int? volume = null)
        {
            if (pIds == null || !pIds.Any()) return new List<PaymentAdviceDetailVm>();

            var paymentsDict = await _context.PaymentTables
                .Where(p => pIds.Contains(p.PId))
                .AsNoTracking()
                .ToDictionaryAsync(p => p.PId, p => p);

            var ordinaryBills = await _context.BillTables
                .Where(b => b.PId.HasValue && pIds.Contains(b.PId.Value))
                .OrderBy(b => b.BillNum)
                .AsNoTracking()
                .ToListAsync();

            var manualPayments = await _context.TblManualBillPayments
                .Include(p => p.ManualBill)
                .Where(p => p.PId.HasValue && pIds.Contains(p.PId.Value) && p.IsConfirmed && p.ManualBill != null && p.ManualBill.IsActive)
                .OrderBy(p => p.ManualBill!.BillNum)
                .AsNoTracking()
                .ToListAsync();

            var ordBillIds = ordinaryBills.Select(b => b.BillID).Distinct().ToList();
            var ordRegisterDict = await LoadBillRegisterRefsAsync(ordBillIds);

            var manBillIds = manualPayments.Select(p => p.ManualBillID).Distinct().ToList();
            var manRegisterDict = await LoadManualBillRegisterRefsAsync(manBillIds);

            if (volume.HasValue)
            {
                ordinaryBills = ordinaryBills
                    .Where(b => MatchesVolumeFilter(volume, b, ordRegisterDict.TryGetValue(b.BillID, out var rr) ? rr : null))
                    .ToList();

                manualPayments = manualPayments
                    .Where(p => MatchesManualVolumeFilter(volume, p.ManualBill!, manRegisterDict.TryGetValue(p.ManualBillID, out var mr) ? mr : null))
                    .ToList();
            }

            var factoriesDict = await _context.TblFactories
                .AsNoTracking()
                .ToDictionaryAsync(f => f.FID, f => f.FactoryName);

            var ordByPid = ordinaryBills.GroupBy(b => b.PId!.Value).ToDictionary(g => g.Key, g => g.ToList());
            var manByPid = manualPayments.GroupBy(p => p.PId!.Value).ToDictionary(g => g.Key, g => g.ToList());

            var result = new List<PaymentAdviceDetailVm>();

            foreach (int pid in pIds)
            {
                if (!paymentsDict.TryGetValue(pid, out var payment)) continue;

                ordByPid.TryGetValue(pid, out var billsInGroup);
                manByPid.TryGetValue(pid, out var manualInGroup);

                billsInGroup ??= new List<BillTable>();
                manualInGroup ??= new List<TblManualBillPayment>();

                if (!billsInGroup.Any() && !manualInGroup.Any()) continue;

                var firstOrd = billsInGroup.FirstOrDefault();
                var firstMan = manualInGroup.FirstOrDefault();
                int? fid = firstOrd?.FID ?? firstMan?.ManualBill?.FID;
                string factName = (fid.HasValue && factoriesDict.TryGetValue(fid.Value, out var fn)) ? fn : "ULTRATECH";

                var refs = new List<BillRegisterRef>();
                bool hasPending = false;
                var items = new List<PaymentRegisterLineItem>();

                foreach (var b in billsInGroup)
                {
                    ordRegisterDict.TryGetValue(b.BillID, out var regRef);
                    string pageDisplay = FormatLineRegisterRef(regRef);
                    if (regRef != null)
                    {
                        refs.Add(regRef);
                    }
                    else
                    {
                        hasPending = true;
                    }

                    items.Add(new PaymentRegisterLineItem
                    {
                        BillID = b.BillID,
                        BillNum = b.BillNum ?? "",
                        PageNumber = pageDisplay,
                        VolumeNumber = regRef?.VolumeNumber,
                        PhysicalPageNumber = regRef?.PageNumber,
                        SerialNumber = regRef?.SerialNumber,
                        Amount = b.ActualAmount ?? 0,
                        Received = b.PaymentReceived ?? 0,
                        Tds = b.Tds ?? 0,
                        Gst = b.Gst ?? 0,
                        Deduction = 0,
                        FactoryName = factName,
                        PaymentDate = payment.PayRecDate
                    });
                }

                foreach (var mp in manualInGroup)
                {
                    var mb = mp.ManualBill!;
                    manRegisterDict.TryGetValue(mb.ManualBillID, out var regRef);
                    string pageDisplay = FormatLineRegisterRef(regRef);
                    if (regRef != null)
                    {
                        refs.Add(regRef);
                    }
                    else
                    {
                        hasPending = true;
                    }

                    items.Add(new PaymentRegisterLineItem
                    {
                        BillID = 0,
                        ManualBillID = mb.ManualBillID,
                        BillNum = mb.BillNum ?? "",
                        PageNumber = pageDisplay,
                        VolumeNumber = regRef?.VolumeNumber,
                        PhysicalPageNumber = regRef?.PageNumber,
                        SerialNumber = regRef?.SerialNumber,
                        Amount = (double)mb.ActualAmount,
                        Received = (double)mp.PaymentReceivedAmount,
                        Tds = (double)mp.TDSAmount,
                        Gst = (double)mb.GstAmount,
                        Deduction = (double)mp.ShortageDeduction,
                        FactoryName = factName,
                        PaymentDate = payment.PayRecDate
                    });
                }

                items = items.OrderBy(i => i.BillNum).ToList();

                string physicalPagesStr = FormatAdvicePhysicalPages(refs, hasPending);

                double totalAmt = items.Sum(i => i.Amount);
                double totalRec = items.Sum(i => i.Received);
                double totalTds = items.Sum(i => i.Tds);
                double totalGst = items.Sum(i => i.Gst);
                double totalDed = payment.Shortage ?? 0;
                double totalEarlyBankFeeDiscount = payment.EarlyBankFeeDiscount
                    ?? billsInGroup.Sum(b => b.EarlyBankFeeDiscount ?? 0);

                result.Add(new PaymentAdviceDetailVm
                {
                    PId = payment.PId,
                    AdviceReference = payment.DocNumber ?? $"PID-{payment.PId}",
                    PaymentDate = payment.PayRecDate,
                    FID = fid,
                    FactoryName = factName,
                    PhysicalPages = physicalPagesStr,
                    Items = items,
                    TotalAmount = totalAmt,
                    TotalReceived = totalRec,
                    TotalTds = totalTds,
                    TotalGst = totalGst,
                    TotalDeduction = totalDed,
                    TotalEarlyBankFeeDiscount = totalEarlyBankFeeDiscount
                });
            }

            return result;
        }
    }
}
