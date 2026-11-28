using ExcelDataReader;
using KhanLogistics.Models;
using KhanLogistics.Models.ViewModel;
using KhanLogistics.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Data;

namespace KhanLogistics.Controllers
{
    public class PaymentController : Controller
    {
        private readonly TransportMgmtContext _transportMgmtContext;
        private readonly IWebHostEnvironment _hostingEnvironment;
        private readonly IMemoryCache _cache;

        public PaymentController(
            TransportMgmtContext context,
            IWebHostEnvironment webHostEnvironment,
            IMemoryCache cache)
        {
            _transportMgmtContext = context;
            _hostingEnvironment = webHostEnvironment;
            _cache = cache;
        }

        private sealed record RegularPaymentPreviewRow(
            int RowNumber,
            int BillId,
            string BillNum,
            string FactoryName,
            string DocNumber,
            DateTime PayRecDate,
            double ActualAmount,
            double PaymentReceived,
            double Tds,
            double Gst,
            double Shortage,
            double EarlyBankFeeDiscount,
            bool RequiresOverwriteConfirmation,
            bool PreserveExistingCoreAmounts);

        private sealed record RegularPaymentPreviewBatch(
            string BatchToken,
            string OwnerKey,
            string FileName,
            DateTime CreatedUtc,
            List<RegularPaymentPreviewRow> ValidRows,
            List<RegularPaymentPreviewItem> AllDisplayItems,
            int TotalScanned);

        private PaymentVm BuildBaseShowBillVm(int? selectedFid = null)
        {
            var vendors = _transportMgmtContext.TblFactories.AsNoTracking().ToList();
            var vendorsDict = vendors.ToDictionary(v => v.FID, v => v.FactoryName ?? $"Factory {v.FID}");

            return new PaymentVm
            {
                SelectedFID = selectedFid,
                FactoryList = vendors.Select(a => new SelectListItem
                {
                    Text = a.FactoryName,
                    Value = a.FID.ToString(),
                    Selected = selectedFid.HasValue && a.FID == selectedFid.Value
                }).ToList(),
                payments = _transportMgmtContext.BillTables
                    .AsNoTracking()
                    .OrderByDescending(b => b.BillID)
                    .Take(500)
                    .ToList()
                    .Select(a => new PaymentViewModel
                    {
                        FID = a.FID ?? 0,
                        BillId = a.BillID,
                        BillDate = a.BillDate,
                        BillNum = a.BillNum,
                        PaymentReceived = a.PaymentReceived,
                        FactoryName = (a.FID.HasValue && vendorsDict.TryGetValue(a.FID.Value, out var fn)) ? fn : "-"
                    })
                    .ToList()
            };
        }

        [HttpGet]
        public IActionResult ShowBill(int? fid = null)
        {
            return View("ShowBill", BuildBaseShowBillVm(fid));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ShowBill(IFormFile file, int? selectedFid = null)
        {
            var vm = BuildBaseShowBillVm(selectedFid);

            if (file == null || file.Length == 0)
            {
                TempData["ErrorMessage"] = "Please select an Excel file (.xlsx or .xls) to preview.";
                return View("ShowBill", vm);
            }

            try
            {
                System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                using var ms = new MemoryStream();
                await file.CopyToAsync(ms);
                ms.Position = 0;

                using var reader = ExcelReaderFactory.CreateReader(ms);
                DataSet dataSet = reader.AsDataSet();

                if (dataSet == null || dataSet.Tables.Count == 0 || dataSet.Tables[0].Rows.Count < 2)
                {
                    TempData["ErrorMessage"] = "Uploaded file is empty or missing data rows.";
                    return View("ShowBill", vm);
                }

                DataTable dataTable = dataSet.Tables[0];
                int headerRowIndex = 0;
                for (int r = 0; r < Math.Min(dataTable.Rows.Count, 5); r++)
                {
                    bool foundHeader = false;
                    for (int c = 0; c < dataTable.Columns.Count; c++)
                    {
                        string cellValue = dataTable.Rows[r][c]?.ToString()?.ToLower() ?? "";
                        if (cellValue.Contains("bill") || cellValue.Contains("invoice") || cellValue.Contains("amount") || cellValue.Contains("received"))
                        {
                            foundHeader = true;
                            break;
                        }
                    }
                    if (foundHeader)
                    {
                        headerRowIndex = r;
                        break;
                    }
                }

                DataRow headerRow = dataTable.Rows[headerRowIndex];
                int colBillNum = -1, colDocNum = -1, colDate = -1, colActualAmt = -1;
                int colTds = -1, colGst = -1, colPaidAmt = -1, colShortage = -1, colEarlyBankFee = -1;

                for (int c = 0; c < dataTable.Columns.Count; c++)
                {
                    string header = headerRow[c]?.ToString()?.Trim().ToLower() ?? "";
                    if (header == "bill" || header == "bill no" || header == "bill no." || header == "invoice" || header.Contains("bill num") || header.Contains("bill number")) colBillNum = c;
                    else if (header.Contains("early bank fee") || header.Contains("bank fee") || header.Contains("early fee") || header.Contains("discount")) colEarlyBankFee = c;
                    else if (header.Contains("doc") || header.Contains("payment num") || header.Contains("utr") || header.Contains("ref") || header == "page") colDocNum = c;
                    else if (header.Contains("date") || header.Contains("value") || header.Contains("posting") || header.Contains("voucher") || header.Contains("receive date")) colDate = c;
                    else if (header == "amount" || header.Contains("actual") || header.Contains("gross") || (header.Contains("amount") && !header.Contains("paid") && !header.Contains("net") && !header.Contains("received") && !header.Contains("payment") && !header.Contains("r.amount") && !header.Contains("rec") && !header.Contains("fee") && !header.Contains("discount"))) colActualAmt = c;
                    else if (header.Contains("tds")) colTds = c;
                    else if (header.Contains("gst")) colGst = c;
                    else if (header == "received" || header == "paid" || header.Contains("net") || header == "payment" || (header.Contains("payment") && header.Contains("amount")) || header.Contains("r.amount") || header.Contains("clear credit") || header.Contains("rec amount") || header.Contains("received amount")) colPaidAmt = c;
                    else if (header.Contains("shortage") || header.Contains("deduction") || header.Contains("short")) colShortage = c;
                }

                if (colBillNum == -1 || colPaidAmt == -1)
                {
                    TempData["ErrorMessage"] = "Could not identify required 'Bill Number' or 'Received/Paid' column in the Excel file.";
                    return View("ShowBill", vm);
                }

                var factoriesDict = await _transportMgmtContext.TblFactories
                    .AsNoTracking()
                    .ToDictionaryAsync(f => f.FID, f => f.FactoryName ?? $"Factory {f.FID}");

                var allBillsQuery = _transportMgmtContext.BillTables.AsNoTracking();
                if (selectedFid.HasValue)
                {
                    allBillsQuery = allBillsQuery.Where(b => b.FID == selectedFid.Value);
                }
                var candidateBills = await allBillsQuery.ToListAsync();
                var billsByNumber = candidateBills
                    .Where(b => !string.IsNullOrWhiteSpace(b.BillNum))
                    .GroupBy(b => b.BillNum!.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

                var paymentsById = await _transportMgmtContext.PaymentTables
                    .AsNoTracking()
                    .ToDictionaryAsync(p => p.PId, p => p);

                vm.IsPreview = true;
                vm.FileName = Path.GetFileName(file.FileName);
                var validRows = new List<RegularPaymentPreviewRow>();

                for (int i = headerRowIndex + 1; i < dataTable.Rows.Count; i++)
                {
                    DataRow row = dataTable.Rows[i];
                    if (row.ItemArray.All(v => v == null || string.IsNullOrWhiteSpace(v.ToString()))) continue;
                    vm.TotalScanned++;

                    string billNumber = row[colBillNum]?.ToString()?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(billNumber)) continue;

                    double paymentReceived = colPaidAmt >= 0 ? SafeNum(row[colPaidAmt]) : 0;
                    double actualAmt = colActualAmt >= 0 ? SafeNum(row[colActualAmt]) : 0;
                    double tds = colTds >= 0 ? SafeNum(row[colTds]) : 0;
                    double gst = colGst >= 0 ? SafeNum(row[colGst]) : 0;
                    double shortage = colShortage >= 0 ? Math.Abs(SafeNum(row[colShortage])) : 0;
                    double earlyBankFeeDiscount = colEarlyBankFee >= 0 ? Math.Abs(SafeNum(row[colEarlyBankFee])) : 0;
                    string paymentNumber = colDocNum >= 0 ? (row[colDocNum]?.ToString()?.Trim() ?? "") : "";
                    DateTime? parsedDate = colDate >= 0 ? ParseExcelDate(row[colDate]) : null;

                    if (!billsByNumber.TryGetValue(billNumber, out var matches) || matches.Count == 0)
                    {
                        vm.PreviewItems.Add(new RegularPaymentPreviewItem
                        {
                            RowNumber = i + 1,
                            BillNum = billNumber,
                            DocNumber = paymentNumber,
                            PayRecDate = parsedDate,
                            ActualAmount = actualAmt,
                            PaymentReceived = paymentReceived,
                            Tds = tds,
                            Gst = gst,
                            Shortage = shortage,
                            EarlyBankFeeDiscount = earlyBankFeeDiscount,
                            Status = "Unmatched",
                            Message = selectedFid.HasValue
                                ? $"Bill '{billNumber}' not found under selected Factory."
                                : $"Bill '{billNumber}' not found in BillTables."
                        });
                        vm.TotalErrors++;
                        continue;
                    }

                    // Safeguard #6: Never auto-select when duplicate Bill Numbers exist across factories
                    if (matches.Count > 1)
                    {
                        string factoryListStr = string.Join(", ", matches.Select(m =>
                            m.FID.HasValue && factoriesDict.TryGetValue(m.FID.Value, out var fn) ? $"{fn} (ID {m.BillID})" : $"FID {m.FID}"));

                        vm.PreviewItems.Add(new RegularPaymentPreviewItem
                        {
                            RowNumber = i + 1,
                            BillNum = billNumber,
                            DocNumber = paymentNumber,
                            PayRecDate = parsedDate,
                            ActualAmount = actualAmt,
                            PaymentReceived = paymentReceived,
                            Tds = tds,
                            Gst = gst,
                            Shortage = shortage,
                            EarlyBankFeeDiscount = earlyBankFeeDiscount,
                            Status = "Ambiguous",
                            Message = $"Ambiguous: Bill '{billNumber}' exists in multiple factories ({factoryListStr}). Select a specific Factory before uploading."
                        });
                        vm.TotalErrors++;
                        continue;
                    }

                    if (paymentReceived <= 0 || string.IsNullOrWhiteSpace(paymentNumber))
                    {
                        vm.PreviewItems.Add(new RegularPaymentPreviewItem
                        {
                            RowNumber = i + 1,
                            BillNum = billNumber,
                            DocNumber = paymentNumber,
                            PayRecDate = parsedDate,
                            ActualAmount = actualAmt,
                            PaymentReceived = paymentReceived,
                            Shortage = shortage,
                            EarlyBankFeeDiscount = earlyBankFeeDiscount,
                            Status = "Error",
                            Message = "Both Received Amount (> 0) and Payment/Doc Reference are required."
                        });
                        vm.TotalErrors++;
                        continue;
                    }

                    var existingBill = matches[0];
                    string factoryName = (existingBill.FID.HasValue && factoriesDict.TryGetValue(existingBill.FID.Value, out var fName))
                        ? fName
                        : "-";
                    DateTime effectiveDate = parsedDate ?? existingBill.BillDate ?? DateTime.Today;

                    string? existingDoc = null;
                    double? existingShortage = null;
                    if (existingBill.PId.HasValue && paymentsById.TryGetValue(existingBill.PId.Value, out var existingP))
                    {
                        existingDoc = existingP.DocNumber;
                        existingShortage = existingP.Shortage;
                    }
                    double? existingEarlyFee = existingBill.EarlyBankFeeDiscount;

                    bool hasExistingPayment = existingBill.PaymentReceived.HasValue || existingBill.PId.HasValue;
                    bool sameDoc = !string.IsNullOrWhiteSpace(existingDoc)
                        && string.Equals(existingDoc.Trim(), paymentNumber, StringComparison.OrdinalIgnoreCase);
                    bool sameAmt = existingBill.PaymentReceived.HasValue
                        && Math.Abs(existingBill.PaymentReceived.Value - paymentReceived) < 0.01;
                    bool hasNewFee = earlyBankFeeDiscount > 0.004
                        && (!existingEarlyFee.HasValue || Math.Abs(existingEarlyFee.Value - earlyBankFeeDiscount) >= 0.01);
                    bool hasNewDed = shortage > 0.004
                        && (!existingShortage.HasValue || Math.Abs(existingShortage.Value - shortage) >= 0.01);

                    bool isExactSame = hasExistingPayment && sameDoc && sameAmt && !hasNewFee && !hasNewDed;

                    if (isExactSame)
                    {
                        vm.PreviewItems.Add(new RegularPaymentPreviewItem
                        {
                            RowNumber = i + 1,
                            BillId = existingBill.BillID,
                            BillNum = existingBill.BillNum ?? billNumber,
                            FactoryName = factoryName,
                            DocNumber = paymentNumber,
                            PayRecDate = effectiveDate,
                            ActualAmount = actualAmt,
                            PaymentReceived = paymentReceived,
                            Tds = tds,
                            Gst = gst,
                            Shortage = shortage,
                            EarlyBankFeeDiscount = earlyBankFeeDiscount,
                            ExistingPaymentReceived = existingBill.PaymentReceived,
                            ExistingDocNumber = existingDoc,
                            ExistingShortage = existingShortage,
                            ExistingEarlyBankFeeDiscount = existingEarlyFee,
                            Status = "SkippedDuplicate",
                            Message = $"Exact duplicate: already recorded with ₹{existingBill.PaymentReceived:N2} and Ref '{existingDoc}'."
                        });
                        vm.TotalSkipped++;
                        continue;
                    }

                    string status;
                    string message;
                    bool requiresOverwrite = false;
                    bool preserveExistingCoreAmounts = false;

                    if (hasExistingPayment)
                    {
                        preserveExistingCoreAmounts = true;
                        if (sameDoc && (hasNewFee || hasNewDed))
                        {
                            status = "Ready";
                            requiresOverwrite = false;
                            message = $"Existing payment matched (Ref: {existingDoc}); preserves ₹{existingBill.PaymentReceived ?? 0:N2} and updates Fee/Deduction.";
                            vm.TotalReady++;
                        }
                        else
                        {
                            status = "OverwriteWarning";
                            requiresOverwrite = true;
                            message = $"Existing payment found (₹{existingBill.PaymentReceived ?? 0:N2}, Ref: {existingDoc ?? "None"}). Confirm overwrite checkbox to update.";
                            vm.TotalWarnings++;
                        }
                    }
                    else
                    {
                        status = "Ready";
                        message = "Matched & ready to record.";
                        vm.TotalReady++;
                    }

                    vm.PreviewItems.Add(new RegularPaymentPreviewItem
                    {
                        RowNumber = i + 1,
                        BillId = existingBill.BillID,
                        BillNum = existingBill.BillNum ?? billNumber,
                        FactoryName = factoryName,
                        DocNumber = paymentNumber,
                        PayRecDate = effectiveDate,
                        ActualAmount = actualAmt,
                        PaymentReceived = paymentReceived,
                        Tds = tds,
                        Gst = gst,
                        Shortage = shortage,
                        EarlyBankFeeDiscount = earlyBankFeeDiscount,
                        ExistingPaymentReceived = existingBill.PaymentReceived,
                        ExistingDocNumber = existingDoc,
                        ExistingShortage = existingShortage,
                        ExistingEarlyBankFeeDiscount = existingEarlyFee,
                        Status = status,
                        Message = message
                    });

                    validRows.Add(new RegularPaymentPreviewRow(
                        i + 1, existingBill.BillID, existingBill.BillNum ?? billNumber, factoryName,
                        paymentNumber, effectiveDate, actualAmt, paymentReceived, tds, gst, shortage,
                        earlyBankFeeDiscount, requiresOverwrite, preserveExistingCoreAmounts));
                }

                string batchToken = Guid.NewGuid().ToString("N");
                string ownerKey = PaymentSessionHelper.EnsurePreviewOwnerKey(HttpContext);
                var batch = new RegularPaymentPreviewBatch(
                    batchToken,
                    ownerKey,
                    vm.FileName ?? "RegularPayments.xlsx",
                    DateTime.UtcNow,
                    validRows,
                    vm.PreviewItems,
                    vm.TotalScanned);

                _cache.Set($"RegularPayPreview_{batchToken}", batch, new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(20)
                });

                vm.BatchToken = batchToken;
                return View("ShowBill", vm);
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"An error occurred while previewing payments: {ex.Message}";
                return View("ShowBill", vm);
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmShowBill(RegularPaymentConfirmVm confirmModel)
        {
            if (string.IsNullOrWhiteSpace(confirmModel.BatchToken))
            {
                TempData["ErrorMessage"] = "Missing preview batch token. Please upload the Excel file again.";
                return RedirectToAction(nameof(ShowBill));
            }

            string cacheKey = $"RegularPayPreview_{confirmModel.BatchToken.Trim()}";
            if (!_cache.TryGetValue<RegularPaymentPreviewBatch>(cacheKey, out var batch) || batch == null)
            {
                TempData["ErrorMessage"] = "Preview session has expired or was already confirmed. Please upload the Excel file again.";
                return RedirectToAction(nameof(ShowBill));
            }

            string currentOwner = PaymentSessionHelper.GetPreviewOwnerKey(HttpContext);
            if (!string.Equals(batch.OwnerKey, currentOwner, StringComparison.Ordinal))
            {
                TempData["ErrorMessage"] = "Preview batch ownership mismatch. Confirmation denied.";
                return RedirectToAction(nameof(ShowBill));
            }
            _cache.Remove(cacheKey);

            var selectedSet = (confirmModel.SelectedRowNumbers ?? new List<int>()).ToHashSet();
            var overwriteSet = (confirmModel.OverwriteConfirmedRowNumbers ?? new List<int>()).ToHashSet();

            var resultVm = BuildBaseShowBillVm();
            resultVm.IsProcessed = true;
            resultVm.FileName = batch.FileName;
            resultVm.TotalScanned = batch.TotalScanned;

            foreach (var d in batch.AllDisplayItems.Where(x => !x.CanSelect))
            {
                if (d.Status == "SkippedDuplicate") resultVm.TotalSkipped++;
                else resultVm.TotalErrors++;
                resultVm.PreviewItems.Add(d);
            }

            var strategy = _transportMgmtContext.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _transportMgmtContext.Database.BeginTransactionAsync();
                try
                {
                    var paymentCache = new Dictionary<string, PaymentTable>(StringComparer.OrdinalIgnoreCase);
                    var touchedPIds = new HashSet<int>();
                    var batchDeductionByDoc = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

                    foreach (var row in batch.ValidRows)
                    {
                        if (!selectedSet.Contains(row.RowNumber))
                        {
                            resultVm.PreviewItems.Add(new RegularPaymentPreviewItem
                            {
                                RowNumber = row.RowNumber,
                                BillId = row.BillId,
                                BillNum = row.BillNum,
                                FactoryName = row.FactoryName,
                                DocNumber = row.DocNumber,
                                PayRecDate = row.PayRecDate,
                                PaymentReceived = row.PaymentReceived,
                                Shortage = row.Shortage,
                                EarlyBankFeeDiscount = row.EarlyBankFeeDiscount,
                                Status = "SkippedDuplicate",
                                Message = "Deselected by user during preview confirmation."
                            });
                            resultVm.TotalSkipped++;
                            continue;
                        }

                        var existingBill = await _transportMgmtContext.BillTables.FirstOrDefaultAsync(b => b.BillID == row.BillId);
                        if (existingBill == null)
                        {
                            resultVm.PreviewItems.Add(new RegularPaymentPreviewItem
                            {
                                RowNumber = row.RowNumber,
                                BillNum = row.BillNum,
                                Status = "Unmatched",
                                Message = "Bill no longer exists at commit time."
                            });
                            resultVm.TotalErrors++;
                            continue;
                        }

                        // Commit-time revalidation against live DB
                        bool hasLivePayment = existingBill.PaymentReceived.HasValue || existingBill.PId.HasValue;
                        if (hasLivePayment && row.RequiresOverwriteConfirmation && !overwriteSet.Contains(row.RowNumber))
                        {
                            resultVm.PreviewItems.Add(new RegularPaymentPreviewItem
                            {
                                RowNumber = row.RowNumber,
                                BillId = row.BillId,
                                BillNum = row.BillNum,
                                FactoryName = row.FactoryName,
                                DocNumber = row.DocNumber,
                                PayRecDate = row.PayRecDate,
                                PaymentReceived = row.PaymentReceived,
                                Shortage = row.Shortage,
                                EarlyBankFeeDiscount = row.EarlyBankFeeDiscount,
                                Status = "SkippedDuplicate",
                                Message = "Skipped: Existing payment found at commit time without explicit overwrite confirmation."
                            });
                            resultVm.TotalSkipped++;
                            continue;
                        }

                        PaymentTable? payEntity = null;
                        if (hasLivePayment && row.PreserveExistingCoreAmounts && existingBill.PId.HasValue && !row.RequiresOverwriteConfirmation)
                        {
                            payEntity = await _transportMgmtContext.PaymentTables.FirstOrDefaultAsync(p => p.PId == existingBill.PId.Value);
                        }

                        if (payEntity == null && !paymentCache.TryGetValue(row.DocNumber, out payEntity))
                        {
                            payEntity = await _transportMgmtContext.PaymentTables
                                .FirstOrDefaultAsync(p => p.DocNumber == row.DocNumber);

                            if (payEntity == null)
                            {
                                payEntity = new PaymentTable
                                {
                                    DocNumber = row.DocNumber,
                                    PayRecDate = row.PayRecDate,
                                    FID = existingBill.FID,
                                    Shortage = 0,
                                    EarlyBankFeeDiscount = 0
                                };
                                _transportMgmtContext.PaymentTables.Add(payEntity);
                                await _transportMgmtContext.SaveChangesAsync();
                            }
                            paymentCache[row.DocNumber] = payEntity;
                        }
                        else if (payEntity != null)
                        {
                            paymentCache[row.DocNumber] = payEntity;
                        }

                        touchedPIds.Add(payEntity!.PId);
                        batchDeductionByDoc[row.DocNumber] = batchDeductionByDoc.GetValueOrDefault(row.DocNumber) + row.Shortage;

                        if (hasLivePayment && row.PreserveExistingCoreAmounts)
                        {
                            // Preserve original PaymentReceived, ActualAmount, Tds, Gst; only fill if null
                            existingBill.PaymentReceived ??= row.PaymentReceived;
                            existingBill.ActualAmount ??= row.ActualAmount;
                            existingBill.Tds ??= row.Tds;
                            existingBill.Gst ??= row.Gst;
                            if (!existingBill.PId.HasValue || row.RequiresOverwriteConfirmation)
                            {
                                existingBill.PId = payEntity.PId;
                            }
                            if (row.EarlyBankFeeDiscount > 0.004)
                            {
                                existingBill.EarlyBankFeeDiscount = row.EarlyBankFeeDiscount;
                            }
                        }
                        else
                        {
                            existingBill.PaymentReceived = row.PaymentReceived;
                            existingBill.ActualAmount = row.ActualAmount;
                            existingBill.Tds = row.Tds;
                            existingBill.Gst = row.Gst;
                            existingBill.PId = payEntity.PId;
                            if (row.EarlyBankFeeDiscount > 0.004)
                            {
                                existingBill.EarlyBankFeeDiscount = row.EarlyBankFeeDiscount;
                            }
                            else
                            {
                                existingBill.EarlyBankFeeDiscount ??= 0;
                            }
                        }
                        _transportMgmtContext.BillTables.Update(existingBill);

                        resultVm.PreviewItems.Add(new RegularPaymentPreviewItem
                        {
                            RowNumber = row.RowNumber,
                            BillId = row.BillId,
                            BillNum = row.BillNum,
                            FactoryName = row.FactoryName,
                            DocNumber = row.DocNumber,
                            PayRecDate = row.PayRecDate,
                            ActualAmount = existingBill.ActualAmount ?? row.ActualAmount,
                            PaymentReceived = existingBill.PaymentReceived ?? row.PaymentReceived,
                            Tds = existingBill.Tds ?? row.Tds,
                            Gst = existingBill.Gst ?? row.Gst,
                            Shortage = row.Shortage,
                            EarlyBankFeeDiscount = existingBill.EarlyBankFeeDiscount ?? row.EarlyBankFeeDiscount,
                            Status = "Recorded",
                            Message = hasLivePayment
                                ? $"Existing payment updated (PId: {payEntity.PId})."
                                : $"Payment recorded (PId: {payEntity.PId})."
                        });
                        resultVm.TotalRecorded++;
                    }

                    await _transportMgmtContext.SaveChangesAsync();

                    // Update PaymentTable-level Shortage (Deduction) and EarlyBankFeeDiscount without double-counting or erasing existing non-zero values
                    foreach (int pid in touchedPIds)
                    {
                        var payEntity = await _transportMgmtContext.PaymentTables.FirstOrDefaultAsync(p => p.PId == pid);
                        if (payEntity == null) continue;

                        double sumFee = await _transportMgmtContext.BillTables
                            .Where(b => b.PId == pid)
                            .SumAsync(b => b.EarlyBankFeeDiscount ?? 0);
                        if (sumFee > 0.004)
                        {
                            payEntity.EarlyBankFeeDiscount = sumFee;
                        }

                        if (!string.IsNullOrWhiteSpace(payEntity.DocNumber) &&
                            batchDeductionByDoc.TryGetValue(payEntity.DocNumber, out double batchDed) &&
                            batchDed > 0.004)
                        {
                            payEntity.Shortage = batchDed;
                        }

                        _transportMgmtContext.PaymentTables.Update(payEntity);
                    }

                    await _transportMgmtContext.SaveChangesAsync();
                    await transaction.CommitAsync();
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });

            resultVm.PreviewItems = resultVm.PreviewItems.OrderBy(i => i.RowNumber).ToList();
            TempData["SuccessMessage"] = $"Regular payment batch '{batch.FileName}': {resultVm.TotalRecorded} recorded, {resultVm.TotalSkipped} skipped, {resultVm.TotalErrors} error(s).";
            return View("ShowBill", resultVm);
        }

        private double SafeNum(object value)
        {
            if (value == null || value == DBNull.Value) return 0;
            string s = value.ToString()?.Replace(",", "").Trim() ?? "";
            return double.TryParse(s, out double n) ? n : 0;
        }

        private DateTime? ParseExcelDate(object value)
        {
            if (value == null || value == DBNull.Value) return null;
            if (value is DateTime dt) return dt;
            string s = value.ToString()?.Trim() ?? "";
            if (double.TryParse(s, out double d))
            {
                try { return DateTime.FromOADate(d); } catch { }
            }

            string[] formats = {
                "dd.MM.yyyy", "dd.MM.yy",
                "dd-MM-yyyy", "dd-MM-yy",
                "dd/MM/yyyy", "dd/MM/yy",
                "d.M.yyyy", "d.M.yy",
                "dd-MMM-yy", "dd-MMM-yyyy",
                "yyyy-MM-dd"
            };

            if (DateTime.TryParseExact(s, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime exactRes))
                return exactRes;

            if (DateTime.TryParse(s, System.Globalization.CultureInfo.GetCultureInfo("en-IN"), System.Globalization.DateTimeStyles.None, out DateTime res))
                return res;

            return null;
        }
    }
}
