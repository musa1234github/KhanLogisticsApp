using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ExcelDataReader;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Caching.Memory;
using Newtonsoft.Json;
using OfficeOpenXml;
using KhanLogistics.Models;
using KhanLogistics.Models.ViewModel;
using KhanLogistics.Services;

namespace KhanLogistics.Controllers
{
    public class ManualBillController : Controller
    {
        private readonly TransportMgmtContext _context;
        private readonly IWebHostEnvironment _env;
        private readonly IMemoryCache _cache;

        public ManualBillController(TransportMgmtContext context, IWebHostEnvironment env, IMemoryCache cache)
        {
            _context = context;
            _env = env;
            _cache = cache;
        }

        // =========================================================================
        // 1. BILL NUMBER NORMALIZATION & IN-MEMORY MATCHING HELPERS
        // =========================================================================
        public static string NormalizeBillNumber(string? billNum)
        {
            if (string.IsNullOrWhiteSpace(billNum)) return string.Empty;
            string normalized = billNum.Trim();
            normalized = Regex.Replace(normalized, @"\s+", " ");
            return normalized.ToUpperInvariant();
        }

        public static string CanonicalizeBillNumber(string? billNum)
        {
            if (string.IsNullOrWhiteSpace(billNum)) return string.Empty;
            // Strip whitespace and common punctuation characters: -, /, ., _, :, ,, space
            string clean = Regex.Replace(billNum.Trim(), @"[\s\-_/.:,]+", "");
            return clean.ToUpperInvariant();
        }

        public static string NormalizeName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            string normalized = name.Trim();
            normalized = Regex.Replace(normalized, @"\s+", " ");
            return normalized.ToUpperInvariant();
        }

        public class ManualBillMatchResult
        {
            public TblManualBill? Bill { get; set; }
            public string Status { get; set; } = "Unmatched"; // "Matched", "Unmatched", "Ambiguous"
            public string Message { get; set; } = string.Empty;
            public List<TblManualBill> Candidates { get; set; } = new List<TblManualBill>();
        }

        private static ManualBillMatchResult MatchManualBill(IEnumerable<TblManualBill> activeBills, string? inputBillNum)
        {
            var result = new ManualBillMatchResult();
            if (string.IsNullOrWhiteSpace(inputBillNum))
            {
                result.Status = "Unmatched";
                result.Message = "Bill number is required.";
                return result;
            }

            string raw = inputBillNum.Trim();
            string norm = NormalizeBillNumber(raw);
            string canon = CanonicalizeBillNumber(raw);

            // 1. Exact case-insensitive match on trimmed BillNum
            var exactMatches = activeBills.Where(b => string.Equals(b.BillNum?.Trim(), raw, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exactMatches.Count == 1)
            {
                result.Bill = exactMatches[0];
                result.Status = "Matched";
                result.Message = "Exact match found.";
                return result;
            }
            if (exactMatches.Count > 1)
            {
                result.Status = "Ambiguous";
                result.Candidates = exactMatches;
                result.Message = $"Multiple active manual bills ({string.Join(", ", exactMatches.Select(m => m.BillNum))}) have the exact number '{raw}'. Match is ambiguous; bill was not updated.";
                return result;
            }

            // 2. Normalized match (whitespace collapsed, uppercase)
            var normMatches = activeBills.Where(b => NormalizeBillNumber(b.BillNum) == norm).ToList();
            if (normMatches.Count == 1)
            {
                result.Bill = normMatches[0];
                result.Status = "Matched";
                result.Message = "Normalized match found.";
                return result;
            }
            if (normMatches.Count > 1)
            {
                result.Status = "Ambiguous";
                result.Candidates = normMatches;
                result.Message = $"Multiple active manual bills ({string.Join(", ", normMatches.Select(m => m.BillNum))}) match the normalized number '{raw}'. Match is ambiguous; bill was not updated.";
                return result;
            }

            // 3. Canonical match (whitespace and punctuation differences ignored)
            if (!string.IsNullOrWhiteSpace(canon))
            {
                var canonMatches = activeBills.Where(b => CanonicalizeBillNumber(b.BillNum) == canon).ToList();
                if (canonMatches.Count == 1)
                {
                    result.Bill = canonMatches[0];
                    result.Status = "Matched";
                    result.Message = $"Match found with punctuation/spacing variations for '{raw}'.";
                    return result;
                }
                if (canonMatches.Count > 1)
                {
                    result.Status = "Ambiguous";
                    result.Candidates = canonMatches;
                    result.Message = $"Multiple active manual bills ({string.Join(", ", canonMatches.Select(m => m.BillNum))}) match the punctuation-normalized number '{raw}'. Match is ambiguous; bill was not updated.";
                    return result;
                }
            }

            // 4. No matches found
            result.Status = "Unmatched";
            result.Message = $"No active manual bill found with number '{raw}'.";
            return result;
        }

        private async Task<ManualBillMatchResult> FindActiveManualBillAsync(string? inputBillNum)
        {
            if (string.IsNullOrWhiteSpace(inputBillNum))
            {
                return new ManualBillMatchResult
                {
                    Status = "Unmatched",
                    Message = "Bill number is required."
                };
            }

            string raw = inputBillNum.Trim();

            // Retrieve only the necessary active manual bill records from SQL
            var activeBills = await _context.TblManualBills
                .Where(b => b.IsActive)
                .ToListAsync();

            var match = MatchManualBill(activeBills, raw);
            if (match.Status == "Matched" && match.Bill != null)
            {
                // Identify the matching bill by its database ID
                int billId = match.Bill.ManualBillID;
                var trackedBill = await _context.TblManualBills.FirstOrDefaultAsync(b => b.ManualBillID == billId);
                match.Bill = trackedBill;
            }
            return match;
        }

        // =========================================================================
        // 2. INDEX / LIST VIEW
        // =========================================================================
        [Route("ManualBill")]
        [Route("ManualBill/Index")]
        [HttpGet]
        public async Task<IActionResult> Index(int? fid, int? month, int? year, string? search, string? billType, bool showSuperseded = false)
        {
            ViewBag.Factories = await _context.TblFactories
                .AsNoTracking()
                .Select(f => new SelectListItem { Value = f.FID.ToString(), Text = f.FactoryName })
                .ToListAsync();

            ViewBag.SelectedFID = fid;
            ViewBag.SelectedMonth = month;
            ViewBag.SelectedYear = year;
            ViewBag.Search = search;
            ViewBag.SelectedBillType = billType;
            ViewBag.ShowSuperseded = showSuperseded;

            var query = _context.TblManualBills
                .Include(m => m.Factory)
                .Include(m => m.Payments)
                .Include(m => m.RegisterAssignments)
                .Where(m => showSuperseded ? true : m.IsActive);

            if (fid.HasValue)
            {
                query = query.Where(m => m.FID == fid.Value);
            }

            if (month.HasValue && month.Value > 0)
            {
                query = query.Where(m => m.BillDate.Month == month.Value);
            }

            if (year.HasValue && year.Value > 0)
            {
                query = query.Where(m => m.BillDate.Year == year.Value);
            }

            if (!string.IsNullOrWhiteSpace(billType))
            {
                query = query.Where(m => m.BillDescription == billType);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                string s = search.Trim();
                query = query.Where(m => m.BillNum.Contains(s) || m.VendorName.Contains(s) || (m.Remarks != null && m.Remarks.Contains(s)));
            }

            var bills = await query
                .OrderByDescending(m => m.BillDate)
                .ThenByDescending(m => m.ManualBillID)
                .AsNoTracking()
                .ToListAsync();

            var vmList = new List<ManualBillDetailsVm>();
            foreach (var b in bills)
            {
                var confirmedPayments = b.Payments.Where(p => p.IsConfirmed).ToList();
                decimal totalRec = confirmedPayments.Sum(p => p.PaymentReceivedAmount);
                decimal totalTds = confirmedPayments.Sum(p => p.TDSAmount);
                decimal totalDeduct = confirmedPayments.Sum(p => p.ShortageDeduction);

                var reg = b.RegisterAssignments.FirstOrDefault();

                vmList.Add(new ManualBillDetailsVm
                {
                    ManualBillID = b.ManualBillID,
                    FID = b.FID,
                    FactoryName = b.Factory?.FactoryName ?? $"Factory {b.FID}",
                    VendorName = b.VendorName,
                    BillNum = b.BillNum,
                    BillDate = b.BillDate,
                    BillDescription = b.BillDescription,
                    TaxableAmount = b.TaxableAmount,
                    GstRate = b.GstRate,
                    GstAmount = b.GstAmount,
                    ActualAmount = b.ActualAmount,
                    Deduction = b.Deduction,
                    FinalPrice = b.FinalPrice,
                    GstDate = b.GstDate,
                    ChallanNumber = b.ChallanNumber,
                    LRNumber = b.LRNumber,
                    DispatchQuantity = b.DispatchQuantity,
                    VehicleNumber = b.VehicleNumber,
                    Remarks = b.Remarks,
                    IsActive = b.IsActive,
                    TotalReceived = totalRec,
                    TotalTds = totalTds,
                    TotalDeduction = totalDeduct,
                    IsRegistered = reg != null,
                    RegisteredBookName = reg?.BookId.ToString(),
                    RegisteredPageNumber = reg?.PageNumber,
                    RegisteredSerialNumber = reg?.SerialNumber,
                    IsLocked = reg?.IsLocked ?? false,
                    IsSuperseded = b.IsSuperseded,
                    RevisionNumber = b.RevisionNumber,
                    SupersededByManualBillID = b.SupersededByManualBillID,
                    OriginalManualBillID = b.OriginalManualBillID,
                    RevisionReason = b.RevisionReason,
                    RevisionDate = b.RevisionDate,
                    PdfFilePath = b.PdfFilePath
                });
            }

            return View(vmList);
        }

        // =========================================================================
        // 3. CREATE MANUAL BILL (GET)
        // =========================================================================
        [HttpGet]
        public async Task<IActionResult> Create(int? fid, string? returnUrl)
        {
            var model = new ManualBillCreateVm
            {
                FID = fid ?? 1,
                VendorName = "KHAN TRANSPORT",
                BillDate = DateTime.Today,
                GstRate = 18.00m,
                BillDescription = "Supplementary Bill"
            };

            await PopulateListsAsync(model);
            ViewBag.ReturnUrl = returnUrl;
            return View(model);
        }

        // =========================================================================
        // 4. CREATE MANUAL BILL (POST WITH MANDATORY DUPLICATE CHECK)
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(ManualBillCreateVm model, string? returnUrl)
        {
            // Default VendorName to KHAN TRANSPORT if empty
            if (string.IsNullOrWhiteSpace(model.VendorName))
            {
                model.VendorName = "KHAN TRANSPORT";
            }
            // Auto-calculate financial numbers on server to ensure mathematical consistency
            if (model.TaxableAmount > 0)
            {
                model.GstAmount = Math.Round(model.TaxableAmount * (model.GstRate / 100m), 2);
                model.ActualAmount = Math.Round(model.TaxableAmount + model.GstAmount, 2);
                model.FinalPrice = Math.Round(model.TaxableAmount - model.Deduction, 2);
                if (model.FinalPrice < 0) model.FinalPrice = 0;
            }

            if (!ModelState.IsValid)
            {
                await PopulateListsAsync(model);
                return View(model);
            }

            // ---------------------------------------------------------------------
            // MANDATORY SERVER-SIDE DUPLICATE BILL CHECK (SECTION 5)
            // Identity criteria: Factory ID + Vendor / Transporter + Normalized Bill Number
            // ---------------------------------------------------------------------
            string normalizedInputBill = NormalizeBillNumber(model.BillNum);
            string normalizedInputVendor = NormalizeName(model.VendorName);

            var factory = await _context.TblFactories.FindAsync(model.FID);
            string factoryName = factory?.FactoryName ?? $"Factory {model.FID}";

            // Check 1: Check existing imported bills in BillTables
            var importedCandidateBills = await _context.BillTables
                .Where(b => b.FID == model.FID)
                .AsNoTracking()
                .ToListAsync();

            var matchingImported = importedCandidateBills
                .FirstOrDefault(b => NormalizeBillNumber(b.BillNum) == normalizedInputBill);

            if (matchingImported != null)
            {
                model.IsDuplicateBlocked = true;
                model.PotentialMatches.Add(new ExistingBillMatchInfo
                {
                    Source = "Imported",
                    BillID = matchingImported.BillID,
                    BillNum = matchingImported.BillNum ?? "",
                    FactoryName = factoryName,
                    VendorName = matchingImported.PartyName ?? factoryName,
                    BillDate = matchingImported.BillDate,
                    Amount = (decimal)(matchingImported.ActualAmount ?? 0),
                    MatchReason = "Exact match with existing imported bill for this factory"
                });

                model.DuplicateWarningMessage = $"Duplicate Blocked: Bill '{model.BillNum}' already exists as an imported bill in {factoryName} (Imported Bill ID: {matchingImported.BillID}, Date: {matchingImported.BillDate:dd-MM-yyyy}, Amount: ₹{matchingImported.ActualAmount:N2}). Bills uploaded via Bill Upload cannot be duplicated as manual bills.";
                ModelState.AddModelError("BillNum", model.DuplicateWarningMessage);
                await PopulateListsAsync(model);
                return View(model);
            }

            // Check 2: Check existing manual bills in TblManualBills
            var manualCandidateBills = await _context.TblManualBills
                .Where(m => m.IsActive && m.FID == model.FID)
                .AsNoTracking()
                .ToListAsync();

            var matchingManual = manualCandidateBills
                .FirstOrDefault(m => NormalizeBillNumber(m.BillNum) == normalizedInputBill);

            if (matchingManual != null)
            {
                string normalizedExistingVendor = NormalizeName(matchingManual.VendorName);
                bool sameVendor = normalizedExistingVendor == normalizedInputVendor;

                model.PotentialMatches.Add(new ExistingBillMatchInfo
                {
                    Source = "Manual",
                    BillID = matchingManual.ManualBillID,
                    BillNum = matchingManual.BillNum,
                    FactoryName = factoryName,
                    VendorName = matchingManual.VendorName,
                    BillDate = matchingManual.BillDate,
                    Amount = matchingManual.ActualAmount,
                    MatchReason = sameVendor 
                        ? "Exact duplicate match (Same Factory, Vendor, and Bill Number)" 
                        : "Ambiguous match (Same Factory and Bill Number under different/similar vendor)"
                });

                if (sameVendor)
                {
                    model.IsDuplicateBlocked = true;
                    model.DuplicateWarningMessage = $"Duplicate Blocked: A manual bill with number '{model.BillNum}' already exists for vendor '{matchingManual.VendorName}' under {factoryName} (Manual Bill ID: {matchingManual.ManualBillID}, Date: {matchingManual.BillDate:dd-MM-yyyy}, Amount: ₹{matchingManual.ActualAmount:N2}).";
                    ModelState.AddModelError("BillNum", model.DuplicateWarningMessage);
                    await PopulateListsAsync(model);
                    return View(model);
                }
                else
                {
                    // Check ambiguous vendor similarity
                    bool isAmbiguous = normalizedExistingVendor.Contains(normalizedInputVendor) || 
                                       normalizedInputVendor.Contains(normalizedExistingVendor);
                    if (isAmbiguous)
                    {
                        model.IsAmbiguousMatch = true;
                        model.DuplicateWarningMessage = $"Ambiguous Match Detected: Bill number '{model.BillNum}' already exists in {factoryName} under vendor '{matchingManual.VendorName}'. Please review the matching record below.";
                        ModelState.AddModelError("VendorName", model.DuplicateWarningMessage);
                        await PopulateListsAsync(model);
                        return View(model);
                    }
                }
            }

            // ---------------------------------------------------------------------
            // TRANSACTION-SAFE ATOMIC INSERTION & AUDIT LOGGING
            // ---------------------------------------------------------------------
            int newBillId = 0;
            string newBillNum = "";
            string newBillDesc = "";

            var strategy = _context.Database.CreateExecutionStrategy();
            try
            {
                await strategy.ExecuteAsync(async () =>
                {
                    using var transaction = await _context.Database.BeginTransactionAsync();
                    try
                    {
                        string? documentNote = null;
                        if (model.SupportingDocument != null && model.SupportingDocument.Length > 0)
                        {
                            string uploadsFolder = Path.Combine(_env.WebRootPath, "uploads", "manual_bills");
                            Directory.CreateDirectory(uploadsFolder);
                            string safeFileName = $"{Guid.NewGuid():N}_{Path.GetFileName(model.SupportingDocument.FileName)}";
                            string filePath = Path.Combine(uploadsFolder, safeFileName);
                            using (var stream = new FileStream(filePath, FileMode.Create))
                            {
                                await model.SupportingDocument.CopyToAsync(stream);
                            }
                            documentNote = $"[Attachment: /uploads/manual_bills/{safeFileName}]";
                        }

                        string combinedRemarks = string.Join(" ", new[] { model.Remarks?.Trim(), documentNote }.Where(s => !string.IsNullOrEmpty(s)));

                        var newBill = new TblManualBill
                        {
                            FID = model.FID,
                            VendorName = model.VendorName.Trim(),
                            BillNum = model.BillNum.Trim(),
                            BillDate = model.BillDate,
                            BillDescription = model.BillDescription,
                            TaxableAmount = model.TaxableAmount,
                            GstRate = model.GstRate,
                            GstAmount = model.GstAmount,
                            ActualAmount = model.ActualAmount,
                            Deduction = model.Deduction,
                            FinalPrice = model.FinalPrice,
                            ChallanNumber = string.IsNullOrWhiteSpace(model.ChallanNumber) ? null : model.ChallanNumber.Trim(),
                            LRNumber = string.IsNullOrWhiteSpace(model.LRNumber) ? null : model.LRNumber.Trim(),
                            DispatchQuantity = model.DispatchQuantity,
                            VehicleNumber = string.IsNullOrWhiteSpace(model.VehicleNumber) ? null : model.VehicleNumber.Trim(),
                            Remarks = string.IsNullOrWhiteSpace(combinedRemarks) ? null : combinedRemarks,
                            IsActive = true,
                            CreatedDate = DateTime.Now,
                            CreatedBy = User?.Identity?.Name ?? "Admin"
                        };

                        _context.TblManualBills.Add(newBill);
                        await _context.SaveChangesAsync();

                        // Audit Trail
                        var audit = new TblManualBillAudit
                        {
                            ManualBillID = newBill.ManualBillID,
                            ActionType = "INSERT",
                            NewValuesJson = JsonConvert.SerializeObject(new
                            {
                                newBill.ManualBillID,
                                newBill.FID,
                                newBill.VendorName,
                                newBill.BillNum,
                                newBill.BillDate,
                                newBill.BillDescription,
                                newBill.TaxableAmount,
                                newBill.GstRate,
                                newBill.GstAmount,
                                newBill.ActualAmount,
                                newBill.FinalPrice,
                                newBill.LRNumber,
                                newBill.DispatchQuantity
                            }),
                            ChangedBy = User?.Identity?.Name ?? "Admin",
                            ChangedDate = DateTime.Now
                        };
                        _context.TblManualBillAudits.Add(audit);
                        await _context.SaveChangesAsync();

                        await transaction.CommitAsync();

                        newBillId = newBill.ManualBillID;
                        newBillNum = newBill.BillNum;
                        newBillDesc = newBill.BillDescription;
                    }
                    catch
                    {
                        await transaction.RollbackAsync();
                        throw;
                    }
                });

                TempData["SuccessMessage"] = $"Manual Bill '{newBillNum}' ({newBillDesc}) created successfully.";

                // -------------------------------------------------------------
                // AUTOMATIC REGISTER ASSIGNMENT FOR NEWLY CREATED MANUAL BILLS
                // -------------------------------------------------------------
                try
                {
                    await BillRegisterController.AssignUnassignedBillsForMonthInternalAsync(
                        _context, model.FID, model.BillDate.Year, model.BillDate.Month, User?.Identity?.Name ?? "Admin");
                }
                catch (Exception regEx)
                {
                    // Fail-safe: Register assignment error should not prevent bill creation
                    Console.WriteLine($"[AutoRegisterAssign Notice] {regEx.Message}");
                }

                if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                {
                    return Redirect(returnUrl);
                }

                return RedirectToAction(nameof(Details), new { id = newBillId });
            }
            catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
            {
                model.IsDuplicateBlocked = true;
                model.DuplicateWarningMessage = "Database Guard: A manual bill with this exact Bill Number, Vendor, and Factory already exists.";
                ModelState.AddModelError("BillNum", model.DuplicateWarningMessage);
                await PopulateListsAsync(model);
                return View(model);
            }
            catch (Exception ex)
            {
                ModelState.AddModelError("", $"Failed to save manual bill: {ex.Message}");
                await PopulateListsAsync(model);
                return View(model);
            }
        }

        // =========================================================================
        // 5. DETAILS VIEW
        // =========================================================================
        [HttpGet]
        public async Task<IActionResult> Details(int id)
        {
            var bill = await _context.TblManualBills
                .Include(m => m.Factory)
                .Include(m => m.Payments)
                .Include(m => m.RegisterAssignments)
                .Include(m => m.Audits)
                .FirstOrDefaultAsync(m => m.ManualBillID == id);

            if (bill == null)
            {
                TempData["ErrorMessage"] = "Manual bill not found.";
                return RedirectToAction(nameof(Index));
            }

            var confirmedPayments = bill.Payments.Where(p => p.IsConfirmed).ToList();
            decimal totalRec = confirmedPayments.Sum(p => p.PaymentReceivedAmount);
            decimal totalTds = confirmedPayments.Sum(p => p.TDSAmount);
            decimal totalDeduct = confirmedPayments.Sum(p => p.ShortageDeduction);

            var reg = bill.RegisterAssignments.FirstOrDefault();

            var vm = new ManualBillDetailsVm
            {
                ManualBillID = bill.ManualBillID,
                FID = bill.FID,
                FactoryName = bill.Factory?.FactoryName ?? $"Factory {bill.FID}",
                VendorName = bill.VendorName,
                BillNum = bill.BillNum,
                BillDate = bill.BillDate,
                BillDescription = bill.BillDescription,
                TaxableAmount = bill.TaxableAmount,
                GstRate = bill.GstRate,
                GstAmount = bill.GstAmount,
                ActualAmount = bill.ActualAmount,
                Deduction = bill.Deduction,
                FinalPrice = bill.FinalPrice,
                GstDate = bill.GstDate,
                ChallanNumber = bill.ChallanNumber,
                LRNumber = bill.LRNumber,
                DispatchQuantity = bill.DispatchQuantity,
                VehicleNumber = bill.VehicleNumber,
                Remarks = bill.Remarks,
                IsActive = bill.IsActive,
                TotalReceived = totalRec,
                TotalTds = totalTds,
                TotalDeduction = totalDeduct,
                IsRegistered = reg != null,
                RegisteredBookName = reg?.BookId.ToString(),
                RegisteredPageNumber = reg?.PageNumber,
                RegisteredSerialNumber = reg?.SerialNumber,
                IsLocked = reg?.IsLocked ?? false,
                IsSuperseded = bill.IsSuperseded,
                RevisionNumber = bill.RevisionNumber,
                SupersededByManualBillID = bill.SupersededByManualBillID,
                OriginalManualBillID = bill.OriginalManualBillID,
                RevisionReason = bill.RevisionReason,
                RevisionDate = bill.RevisionDate,
                PdfFilePath = bill.PdfFilePath,
                Payments = bill.Payments
                    .OrderByDescending(p => p.PaymentReceivedDate)
                    .Select(p => new ManualBillPaymentItemVm
                    {
                        ManualPaymentID = p.ManualPaymentID,
                        PId = p.PId,
                        PaymentReceivedDate = p.PaymentReceivedDate,
                        PaymentReceivedAmount = p.PaymentReceivedAmount,
                        PaymentReference = p.PaymentReference,
                        TDSAmount = p.TDSAmount,
                        ShortageDeduction = p.ShortageDeduction,
                        IsConfirmed = p.IsConfirmed,
                        Source = p.Source,
                        Remarks = p.Remarks,
                        CreatedDate = p.CreatedDate,
                        CreatedBy = p.CreatedBy
                    }).ToList()
            };

            // If this bill is superseded and register assignment was transferred to replacement, reflect it
            if (reg == null && bill.IsSuperseded && bill.SupersededByManualBillID.HasValue)
            {
                var repReg = await _context.TblBillRegisters.FirstOrDefaultAsync(r => r.ManualBillID == bill.SupersededByManualBillID.Value);
                if (repReg != null)
                {
                    vm.IsRegistered = true;
                    vm.RegisteredBookName = repReg.BookId.ToString();
                    vm.RegisteredPageNumber = repReg.PageNumber;
                    vm.RegisteredSerialNumber = repReg.SerialNumber;
                    vm.IsLocked = repReg.IsLocked;
                }
            }

            // Load complete revision history family
            int rootId = bill.OriginalManualBillID ?? bill.ManualBillID;
            var revisionChain = await _context.TblManualBills
                .Where(m => m.ManualBillID == rootId || m.OriginalManualBillID == rootId)
                .OrderBy(m => m.RevisionNumber)
                .AsNoTracking()
                .ToListAsync();

            vm.RevisionHistory = revisionChain.Select(r => new ManualBillRevisionItemVm
            {
                ManualBillID = r.ManualBillID,
                RevisionNumber = r.RevisionNumber,
                Status = r.IsActive ? "Active (Current)" : "Superseded",
                BillDate = r.BillDate,
                BillDescription = r.BillDescription,
                TaxableAmount = r.TaxableAmount,
                GstRate = r.GstRate,
                GstAmount = r.GstAmount,
                ActualAmount = r.ActualAmount,
                RevisionDate = r.RevisionDate,
                RevisionReason = r.RevisionReason,
                ChangedBy = r.ModifiedBy ?? r.CreatedBy,
                PdfFilePath = r.PdfFilePath
            }).ToList();

            ViewBag.Audits = bill.Audits.OrderByDescending(a => a.ChangedDate).ToList();
            ViewBag.CanDeletePayment = PaymentSessionHelper.IsAuthorizedForPaymentDeletion(HttpContext);

            var sharedPIds = new HashSet<int>();
            foreach (var p in bill.Payments.Where(x => x.PId.HasValue))
            {
                var usage = await PaymentAuditService.GetSharedPIdUsageAsync(_context, p.PId, p.ManualPaymentID);
                if (usage != null && usage.IsShared)
                {
                    sharedPIds.Add(p.PId!.Value);
                }
            }
            ViewBag.SharedPIds = sharedPIds;
            return View(vm);
        }

        // =========================================================================
        // 6. MANUAL SINGLE PAYMENT ENTRY DISABLED (REPLACED BY EXCEL PREVIEW/CONFIRM)
        //    & INDIVIDUAL PAYMENT DELETION (WITH AUDIT + SHARED PId PROTECTION)
        // =========================================================================
        [HttpGet]
        public IActionResult AddPayment(int id)
        {
            TempData["ErrorMessage"] = "Manual single-payment entry has been disabled. Please use the Excel Payment Upload (Preview & Confirm) workflow.";
            return RedirectToAction(nameof(UploadPayment));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult AddPayment(ManualBillPaymentCreateVm model)
        {
            TempData["ErrorMessage"] = "Manual single-payment entry has been disabled. Please use the Excel Payment Upload (Preview & Confirm) workflow.";
            return RedirectToAction(nameof(UploadPayment));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeletePayment(int manualPaymentId, int manualBillId, string deletionReason)
        {
            if (!PaymentSessionHelper.IsAuthorizedForPaymentDeletion(HttpContext))
            {
                return StatusCode(Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden);
            }

            if (string.IsNullOrWhiteSpace(deletionReason) || deletionReason.Trim().Length < 5)
            {
                TempData["ErrorMessage"] = "A valid deletion reason (minimum 5 characters) is required.";
                return RedirectToAction(nameof(Details), new { id = manualBillId });
            }

            var payment = await _context.TblManualBillPayments
                .Include(p => p.ManualBill)
                .FirstOrDefaultAsync(p => p.ManualPaymentID == manualPaymentId && p.ManualBillID == manualBillId);

            if (payment == null)
            {
                TempData["ErrorMessage"] = $"Payment record #{manualPaymentId} was not found for this bill.";
                return RedirectToAction(nameof(Details), new { id = manualBillId });
            }

            string userName = PaymentSessionHelper.GetCurrentUserName(HttpContext);
            string trimmedReason = deletionReason.Trim();
            DateTime now = DateTime.Now;
            var sharedUsage = await PaymentAuditService.GetSharedPIdUsageAsync(_context, payment.PId, payment.ManualPaymentID);

            var oldSnapshot = new
            {
                payment.ManualPaymentID,
                payment.ManualBillID,
                BillNum = payment.ManualBill?.BillNum,
                payment.PId,
                payment.PaymentReference,
                payment.PaymentReceivedDate,
                payment.PaymentReceivedAmount,
                payment.TDSAmount,
                payment.ShortageDeduction,
                payment.IsConfirmed,
                payment.Source,
                payment.Remarks,
                payment.CreatedDate,
                payment.CreatedBy
            };

            var newSnapshot = new
            {
                DeletedPaymentId = payment.ManualPaymentID,
                BillNum = payment.ManualBill?.BillNum,
                DeletedAt = now,
                DeletedBy = userName,
                DeletionReason = trimmedReason,
                PId = payment.PId,
                SharedPIdPreserved = payment.PId.HasValue,
                SharedOtherManualPayments = sharedUsage?.OtherManualPaymentsCount ?? 0,
                SharedRegularBills = sharedUsage?.RegularBillsCount ?? 0
            };

            var strategy = _context.Database.CreateExecutionStrategy();
            try
            {
                await strategy.ExecuteAsync(async () =>
                {
                    using var transaction = await _context.Database.BeginTransactionAsync();
                    try
                    {
                        // Delete ONLY this specific TblManualBillPayments row.
                        // Never delete PaymentTables rows (may be shared across multiple bills).
                        int deletedRows = await _context.Database.ExecuteSqlInterpolatedAsync($@"
                            DELETE FROM dbo.TblManualBillPayments
                            WHERE ManualPaymentID = {manualPaymentId} AND ManualBillID = {manualBillId};");

                        if (deletedRows != 1)
                        {
                            throw new InvalidOperationException($"Expected 1 payment row deleted, but affected {deletedRows}.");
                        }

                        PaymentAuditService.AddManualPaymentAudit(
                            _context,
                            manualBillId,
                            "PAYMENT_DELETED",
                            oldSnapshot,
                            newSnapshot,
                            userName,
                            now);

                        await _context.SaveChangesAsync();
                        await transaction.CommitAsync();
                    }
                    catch
                    {
                        await transaction.RollbackAsync();
                        throw;
                    }
                });

                TempData["SuccessMessage"] = $"Deleted payment #{manualPaymentId} (₹{payment.PaymentReceivedAmount:N2}). Balances recalculated and audit logged.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Failed to delete payment #{manualPaymentId}: {ex.Message}";
            }

            return RedirectToAction(nameof(Details), new { id = manualBillId });
        }

        // =========================================================================
        // 7. EDIT MANUAL BILL (GET & POST)
        // =========================================================================
        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            var bill = await _context.TblManualBills
                .Include(m => m.RegisterAssignments)
                .FirstOrDefaultAsync(m => m.ManualBillID == id);

            if (bill == null)
            {
                TempData["ErrorMessage"] = "Manual bill not found.";
                return RedirectToAction(nameof(Index));
            }

            if (bill.IsSuperseded)
            {
                TempData["ErrorMessage"] = "This bill has been superseded and cannot be edited. Please view or revise the active replacement bill.";
                return RedirectToAction(nameof(Details), new { id = bill.SupersededByManualBillID ?? bill.ManualBillID });
            }

            var reg = bill.RegisterAssignments.FirstOrDefault();
            if (reg != null && reg.IsLocked)
            {
                TempData["ErrorMessage"] = "This manual bill is permanently assigned to a locked register page and its accounting fields cannot be edited.";
                return RedirectToAction(nameof(Details), new { id = bill.ManualBillID });
            }

            var model = new ManualBillEditVm
            {
                ManualBillID = bill.ManualBillID,
                FID = bill.FID,
                VendorName = bill.VendorName,
                BillNum = bill.BillNum,
                BillDate = bill.BillDate,
                BillDescription = bill.BillDescription,
                TaxableAmount = bill.TaxableAmount,
                GstRate = bill.GstRate,
                GstAmount = bill.GstAmount,
                ActualAmount = bill.ActualAmount,
                Deduction = bill.Deduction,
                FinalPrice = bill.FinalPrice,
                GstDate = bill.GstDate,
                ChallanNumber = bill.ChallanNumber,
                LRNumber = bill.LRNumber,
                DispatchQuantity = bill.DispatchQuantity,
                VehicleNumber = bill.VehicleNumber,
                Remarks = bill.Remarks,
                IsActive = bill.IsActive
            };

            await PopulateListsAsync(model);
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(ManualBillEditVm model)
        {
            var bill = await _context.TblManualBills
                .Include(m => m.RegisterAssignments)
                .FirstOrDefaultAsync(m => m.ManualBillID == model.ManualBillID);

            if (bill == null)
            {
                TempData["ErrorMessage"] = "Manual bill not found.";
                return RedirectToAction(nameof(Index));
            }

            if (bill.IsSuperseded)
            {
                TempData["ErrorMessage"] = "This bill has been superseded and cannot be edited. Please view or revise the active replacement bill.";
                return RedirectToAction(nameof(Details), new { id = bill.SupersededByManualBillID ?? bill.ManualBillID });
            }

            var reg = bill.RegisterAssignments.FirstOrDefault();
            if (reg != null && reg.IsLocked)
            {
                TempData["ErrorMessage"] = "This manual bill is permanently assigned to a locked register page and its accounting fields cannot be edited.";
                return RedirectToAction(nameof(Details), new { id = bill.ManualBillID });
            }

            if (model.TaxableAmount > 0)
            {
                model.GstAmount = Math.Round(model.TaxableAmount * (model.GstRate / 100m), 2);
                model.ActualAmount = Math.Round(model.TaxableAmount + model.GstAmount, 2);
                model.FinalPrice = Math.Round(model.TaxableAmount - model.Deduction, 2);
                if (model.FinalPrice < 0) model.FinalPrice = 0;
            }

            if (!ModelState.IsValid)
            {
                await PopulateListsAsync(model);
                return View(model);
            }

            // Check duplicate if BillNum or VendorName or FID changed
            string normBill = NormalizeBillNumber(model.BillNum);
            string normVendor = NormalizeName(model.VendorName);

            var duplicate = await _context.TblManualBills
                .Where(m => m.IsActive && m.ManualBillID != model.ManualBillID && m.FID == model.FID)
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.BillNum == model.BillNum.Trim() && m.VendorName == model.VendorName.Trim());

            if (duplicate != null)
            {
                ModelState.AddModelError("BillNum", "A manual bill with this Bill Number already exists for this vendor and factory.");
                await PopulateListsAsync(model);
                return View(model);
            }

            var strategy = _context.Database.CreateExecutionStrategy();
            try
            {
                await strategy.ExecuteAsync(async () =>
                {
                    using var transaction = await _context.Database.BeginTransactionAsync();
                    try
                    {
                        string oldValues = JsonConvert.SerializeObject(bill);

                        bill.FID = model.FID;
                        bill.VendorName = model.VendorName.Trim();
                        bill.BillNum = model.BillNum.Trim();
                        bill.BillDate = model.BillDate;
                        bill.BillDescription = model.BillDescription;
                        bill.TaxableAmount = model.TaxableAmount;
                        bill.GstRate = model.GstRate;
                        bill.GstAmount = model.GstAmount;
                        bill.ActualAmount = model.ActualAmount;
                        bill.Deduction = model.Deduction;
                        bill.FinalPrice = model.FinalPrice;
                        bill.ChallanNumber = string.IsNullOrWhiteSpace(model.ChallanNumber) ? null : model.ChallanNumber.Trim();
                        bill.LRNumber = string.IsNullOrWhiteSpace(model.LRNumber) ? null : model.LRNumber.Trim();
                        bill.DispatchQuantity = model.DispatchQuantity;
                        bill.VehicleNumber = string.IsNullOrWhiteSpace(model.VehicleNumber) ? null : model.VehicleNumber.Trim();
                        bill.Remarks = model.Remarks;
                        bill.ModifiedDate = DateTime.Now;
                        bill.ModifiedBy = User?.Identity?.Name ?? "Admin";

                        await _context.SaveChangesAsync();

                        var audit = new TblManualBillAudit
                        {
                            ManualBillID = bill.ManualBillID,
                            ActionType = "UPDATE",
                            OldValuesJson = oldValues,
                            NewValuesJson = JsonConvert.SerializeObject(bill),
                            ChangedBy = User?.Identity?.Name ?? "Admin",
                            ChangedDate = DateTime.Now
                        };
                        _context.TblManualBillAudits.Add(audit);
                        await _context.SaveChangesAsync();

                        await transaction.CommitAsync();
                    }
                    catch
                    {
                        await transaction.RollbackAsync();
                        throw;
                    }
                });

                TempData["SuccessMessage"] = $"Manual Bill '{bill.BillNum}' updated successfully.";
                return RedirectToAction(nameof(Details), new { id = bill.ManualBillID });
            }
            catch (Exception ex)
            {
                ModelState.AddModelError("", $"Failed to update bill: {ex.Message}");
                await PopulateListsAsync(model);
                return View(model);
            }
        }

        // =========================================================================
        // 7B. REVISE / SUPERSEDE MANUAL BILL (GET & POST)
        // =========================================================================
        [HttpGet]
        public async Task<IActionResult> Revise(int id)
        {
            var bill = await _context.TblManualBills
                .Include(m => m.Factory)
                .Include(m => m.Payments)
                .Include(m => m.RegisterAssignments)
                .FirstOrDefaultAsync(m => m.ManualBillID == id);

            if (bill == null)
            {
                TempData["ErrorMessage"] = "Manual bill not found.";
                return RedirectToAction(nameof(Index));
            }

            if (bill.IsSuperseded)
            {
                TempData["ErrorMessage"] = $"This bill has already been superseded by Revision ManualBillID {bill.SupersededByManualBillID}. Please revise the active bill.";
                return RedirectToAction(nameof(Details), new { id = bill.SupersededByManualBillID ?? bill.ManualBillID });
            }

            var confirmedPayments = bill.Payments.Where(p => p.IsConfirmed).ToList();
            if (confirmedPayments.Any())
            {
                TempData["ErrorMessage"] = $"Safety Check Failed: This bill has {confirmedPayments.Count} recorded payment(s). Superseding or revising a paid or partially-paid bill is not allowed without manual payment resolution.";
                return RedirectToAction(nameof(Details), new { id = bill.ManualBillID });
            }

            var reg = bill.RegisterAssignments.FirstOrDefault();

            var model = new ManualBillReviseVm
            {
                OriginalManualBillID = bill.ManualBillID,
                OriginalBillNum = bill.BillNum,
                FID = bill.FID,
                FactoryName = bill.Factory?.FactoryName ?? $"Factory {bill.FID}",
                VendorName = bill.VendorName,
                OriginalBillDate = bill.BillDate,
                OriginalBillDescription = bill.BillDescription,
                OriginalTaxableAmount = bill.TaxableAmount,
                OriginalGstRate = bill.GstRate,
                OriginalGstAmount = bill.GstAmount,
                OriginalActualAmount = bill.ActualAmount,
                CurrentRevisionNumber = bill.RevisionNumber,
                IsRegistered = reg != null,
                RegisterReference = reg != null ? $"Book {reg.BookId}, Page {reg.PageNumber}, Serial {reg.SerialNumber}, Line {reg.PageLineNumber}" : "Not Registered",

                RevisedBillDate = bill.BillDate,
                RevisedBillDescription = bill.BillDescription == "FASTag Bill" ? "Reimbursement Toll Bill" : bill.BillDescription,
                RevisedTaxableAmount = bill.TaxableAmount,
                RevisedGstRate = bill.GstRate,
                RevisedGstAmount = bill.GstAmount,
                RevisedActualAmount = bill.ActualAmount,
                RevisionReason = string.Empty
            };

            PopulateReviseLists(model);
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Revise(ManualBillReviseVm model)
        {
            var oldBill = await _context.TblManualBills
                .Include(m => m.Factory)
                .Include(m => m.Payments)
                .Include(m => m.RegisterAssignments)
                .FirstOrDefaultAsync(m => m.ManualBillID == model.OriginalManualBillID);

            if (oldBill == null)
            {
                TempData["ErrorMessage"] = "Original manual bill not found.";
                return RedirectToAction(nameof(Index));
            }

            if (oldBill.IsSuperseded)
            {
                TempData["ErrorMessage"] = "This bill has already been superseded.";
                return RedirectToAction(nameof(Details), new { id = oldBill.ManualBillID });
            }

            var confirmedPayments = oldBill.Payments.Where(p => p.IsConfirmed).ToList();
            if (confirmedPayments.Any())
            {
                TempData["ErrorMessage"] = "Cannot revise a bill with confirmed payments.";
                return RedirectToAction(nameof(Details), new { id = oldBill.ManualBillID });
            }

            if (string.IsNullOrWhiteSpace(model.RevisionReason))
            {
                ModelState.AddModelError(nameof(model.RevisionReason), "Revision reason is required to maintain audit integrity.");
            }

            if (model.RevisedTaxableAmount <= 0)
            {
                ModelState.AddModelError(nameof(model.RevisedTaxableAmount), "Revised Taxable Amount must be positive.");
            }

            if (model.RevisedGstAmount <= 0 && model.RevisedGstRate > 0)
            {
                model.RevisedGstAmount = Math.Round((model.RevisedTaxableAmount * model.RevisedGstRate) / 100m, 2);
            }

            if (model.RevisedActualAmount <= 0)
            {
                model.RevisedActualAmount = Math.Round(model.RevisedTaxableAmount + model.RevisedGstAmount, 2);
            }

            if (!ModelState.IsValid)
            {
                PopulateReviseLists(model);
                return View(model);
            }

            string? savedPdfPath = null;
            if (model.RevisedPdfFile != null && model.RevisedPdfFile.Length > 0)
            {
                string uploadsDir = Path.Combine(_env.WebRootPath, "files", "manualbills");
                if (!Directory.Exists(uploadsDir)) Directory.CreateDirectory(uploadsDir);

                string ext = Path.GetExtension(model.RevisedPdfFile.FileName).ToLower();
                if (ext != ".pdf")
                {
                    ModelState.AddModelError(nameof(model.RevisedPdfFile), "Only PDF documents (.pdf) are supported.");
                    PopulateReviseLists(model);
                    return View(model);
                }

                string safeBillNum = Regex.Replace(oldBill.BillNum, @"[^a-zA-Z0-9_\-]", "_");
                string uniqueFileName = $"{safeBillNum}_Rev{oldBill.RevisionNumber + 1}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string filePath = Path.Combine(uploadsDir, uniqueFileName);

                using (var fileStream = new FileStream(filePath, FileMode.Create))
                {
                    await model.RevisedPdfFile.CopyToAsync(fileStream);
                }
                savedPdfPath = $"/files/manualbills/{uniqueFileName}";
            }

            string actorName = User?.Identity?.Name ?? "Admin";
            DateTime now = DateTime.Now;

            var executionStrategy = _context.Database.CreateExecutionStrategy();
            await executionStrategy.ExecuteAsync(async () =>
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    // 1. Supersede old bill
                    string oldValuesJson = JsonConvert.SerializeObject(new
                    {
                        oldBill.ManualBillID,
                        oldBill.BillNum,
                        oldBill.TaxableAmount,
                        oldBill.GstAmount,
                        oldBill.ActualAmount,
                        oldBill.IsActive,
                        oldBill.RevisionNumber
                    });

                    oldBill.IsActive = false;
                    oldBill.IsSuperseded = true;
                    oldBill.RevisionDate = now;
                    oldBill.RevisionReason = model.RevisionReason;
                    oldBill.ModifiedDate = now;
                    oldBill.ModifiedBy = actorName;

                    await _context.SaveChangesAsync();

                    // 2. Insert revised new bill
                    int rootId = oldBill.OriginalManualBillID ?? oldBill.ManualBillID;
                    int newRevNum = oldBill.RevisionNumber + 1;

                    var newBill = new TblManualBill
                    {
                        FID = oldBill.FID,
                        VendorName = oldBill.VendorName,
                        BillNum = oldBill.BillNum,
                        BillDate = model.RevisedBillDate,
                        BillDescription = model.RevisedBillDescription,
                        TaxableAmount = model.RevisedTaxableAmount,
                        GstRate = model.RevisedGstRate,
                        GstAmount = model.RevisedGstAmount,
                        ActualAmount = model.RevisedActualAmount,
                        Deduction = 0.00m,
                        FinalPrice = model.RevisedTaxableAmount,
                        GstDate = oldBill.GstDate,
                        ChallanNumber = oldBill.ChallanNumber,
                        LRNumber = oldBill.LRNumber,
                        DispatchQuantity = oldBill.DispatchQuantity,
                        VehicleNumber = oldBill.VehicleNumber,
                        Remarks = string.IsNullOrWhiteSpace(model.Remarks)
                            ? $"Revision #{newRevNum} of Bill {oldBill.BillNum} (Replaced ManualBillID {oldBill.ManualBillID})"
                            : model.Remarks,
                        IsActive = true,
                        IsSuperseded = false,
                        OriginalManualBillID = rootId,
                        RevisionNumber = newRevNum,
                        RevisionDate = now,
                        RevisionReason = model.RevisionReason,
                        PdfFilePath = savedPdfPath,
                        CreatedDate = now,
                        CreatedBy = actorName
                    };

                    _context.TblManualBills.Add(newBill);
                    await _context.SaveChangesAsync();

                    // 3. Link old bill to new bill
                    oldBill.SupersededByManualBillID = newBill.ManualBillID;

                    // 4. Update register assignment if original was assigned
                    var regAssignment = oldBill.RegisterAssignments.FirstOrDefault();
                    if (regAssignment != null)
                    {
                        regAssignment.ManualBillID = newBill.ManualBillID;
                        regAssignment.Notes = $"Revision #{newRevNum} on {now:dd-MM-yyyy} (Superseded ManualBillID {oldBill.ManualBillID}). {regAssignment.Notes ?? ""}".Trim();

                        _context.TblBillRegisterHistories.Add(new TblBillRegisterHistory
                        {
                            BillID = null,
                            ManualBillID = newBill.ManualBillID,
                            BookId = regAssignment.BookId,
                            ActionType = "REASSIGNED",
                            OldPageNumber = regAssignment.PageNumber,
                            OldSerialNumber = regAssignment.SerialNumber,
                            OldPageLineNumber = regAssignment.PageLineNumber,
                            NewPageNumber = regAssignment.PageNumber,
                            NewSerialNumber = regAssignment.SerialNumber,
                            NewPageLineNumber = regAssignment.PageLineNumber,
                            Reason = $"Bill revised from ₹{oldBill.ActualAmount:N2} to ₹{newBill.ActualAmount:N2} (Ref: Replacement ManualBillID {newBill.ManualBillID}). Reason: {model.RevisionReason}",
                            ChangedBy = actorName,
                            ChangedDate = now
                        });
                    }

                    // 5. Add audit log entries
                    _context.TblManualBillAudits.Add(new TblManualBillAudit
                    {
                        ManualBillID = oldBill.ManualBillID,
                        ActionType = "SUPERSEDED",
                        OldValuesJson = oldValuesJson,
                        NewValuesJson = JsonConvert.SerializeObject(new
                        {
                            IsActive = false,
                            IsSuperseded = true,
                            SupersededByManualBillID = newBill.ManualBillID,
                            model.RevisionReason
                        }),
                        ChangedBy = actorName,
                        ChangedDate = now
                    });

                    _context.TblManualBillAudits.Add(new TblManualBillAudit
                    {
                        ManualBillID = newBill.ManualBillID,
                        ActionType = "REVISED_CREATE",
                        OldValuesJson = oldValuesJson,
                        NewValuesJson = JsonConvert.SerializeObject(new
                        {
                            newBill.ManualBillID,
                            newBill.BillNum,
                            newBill.TaxableAmount,
                            newBill.GstAmount,
                            newBill.ActualAmount,
                            newBill.RevisionNumber,
                            newBill.PdfFilePath,
                            model.RevisionReason
                        }),
                        ChangedBy = actorName,
                        ChangedDate = now
                    });

                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    TempData["SuccessMessage"] = $"Bill {newBill.BillNum} successfully revised to Revision #{newRevNum} (Amount: ₹{newBill.ActualAmount:N2}). Original bill preserved as superseded.";
                    model.OriginalManualBillID = newBill.ManualBillID; // Used for redirect
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });

            return RedirectToAction(nameof(Details), new { id = model.OriginalManualBillID });
        }

        private void PopulateReviseLists(ManualBillReviseVm model)
        {
            model.BillTypeList = new List<SelectListItem>
            {
                new SelectListItem { Value = "Reimbursement Toll Bill", Text = "Reimbursement Toll Bill", Selected = model.RevisedBillDescription == "Reimbursement Toll Bill" },
                new SelectListItem { Value = "FASTag Bill", Text = "FASTag Bill", Selected = model.RevisedBillDescription == "FASTag Bill" },
                new SelectListItem { Value = "Supplementary Bill", Text = "Supplementary Bill", Selected = model.RevisedBillDescription == "Supplementary Bill" },
                new SelectListItem { Value = "Adjustment Bill", Text = "Adjustment Bill", Selected = model.RevisedBillDescription == "Adjustment Bill" },
                new SelectListItem { Value = "Other Non-Dispatch Charges", Text = "Other Non-Dispatch Charges", Selected = model.RevisedBillDescription == "Other Non-Dispatch Charges" }
            };
        }

        // =========================================================================
        // 8. PRIVATE HELPER METHODS
        // =========================================================================
        private async Task PopulateListsAsync(ManualBillCreateVm model)
        {
            model.FactoryList = await _context.TblFactories
                .AsNoTracking()
                .Select(f => new SelectListItem
                {
                    Value = f.FID.ToString(),
                    Text = f.FactoryName,
                    Selected = f.FID == model.FID
                })
                .ToListAsync();

            model.BillTypeList = new List<SelectListItem>
            {
                new SelectListItem { Value = "Supplementary Bill", Text = "Supplementary Bill", Selected = model.BillDescription == "Supplementary Bill" },
                new SelectListItem { Value = "FASTag Bill", Text = "FASTag Bill", Selected = model.BillDescription == "FASTag Bill" },
                new SelectListItem { Value = "Adjustment Bill", Text = "Adjustment Bill", Selected = model.BillDescription == "Adjustment Bill" },
                new SelectListItem { Value = "Other Non-Dispatch Charges", Text = "Other Non-Dispatch Charges", Selected = model.BillDescription == "Other Non-Dispatch Charges" }
            };
        }

        private static bool IsUniqueConstraintViolation(DbUpdateException ex)
        {
            if (ex.InnerException is SqlException sqlEx)
            {
                return sqlEx.Number == 2601 || sqlEx.Number == 2627;
            }
            return false;
        }

        // =========================================================================
        // 9. RECORD / UPLOAD MANUAL BILL PAYMENT (GET & POST)
        // =========================================================================
        private sealed record ManualBillPreviewRow(
            int RowNumber,
            int ManualBillID,
            string BillNum,
            string FactoryName,
            string? BankRefNo,
            DateTime PaymentDate,
            decimal BillActualAmount,
            decimal ExistingSettledAmount,
            decimal Amount,
            decimal Received,
            decimal Tds,
            decimal Gst,
            decimal Deduction,
            int DuplicateSeverity,
            string DuplicateCategory,
            string Status,
            string Message);

        private sealed record ManualBillPreviewBatch(
            string BatchToken,
            string OwnerKey,
            string FileName,
            DateTime CreatedUtc,
            List<ManualBillPreviewRow> ValidRows,
            List<ManualBillPaymentUploadItem> AllDisplayItems,
            int TotalScanned);

        [HttpGet]
        public IActionResult DownloadPaymentTemplate()
        {
            using var pkg = new ExcelPackage();
            var ws = pkg.Workbook.Worksheets.Add("ManualBillPayments");
            string[] headers = { "Bill Number", "Bank Ref No", "Value date", "Amount", "Tds", "GST", "Received", "Deduction" };
            for (int i = 0; i < headers.Length; i++)
            {
                ws.Cells[1, i + 1].Value = headers[i];
                ws.Cells[1, i + 1].Style.Font.Bold = true;
            }
            ws.Cells[2, 1].Value = "2309775-27-461";
            ws.Cells[2, 2].Value = "UTR123456789";
            ws.Cells[2, 3].Value = DateTime.Today.ToString("dd-MM-yyyy");
            ws.Cells[2, 4].Value = 1737475.66;
            ws.Cells[2, 5].Value = 147244.00;
            ws.Cells[2, 6].Value = 265038.66;
            ws.Cells[2, 7].Value = 1325193.00;
            ws.Cells[2, 8].Value = 7695.00;
            ws.Cells.AutoFitColumns();

            return File(
                pkg.GetAsByteArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "ManualBill_Payment_Template.xlsx");
        }

        [HttpGet]
        public IActionResult UploadPayment()
        {
            return View(new ManualBillPaymentUploadVm());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UploadPayment(ManualBillPaymentUploadVm model)
        {
            if (model.File == null || model.File.Length == 0)
            {
                TempData["ErrorMessage"] = "Please select an Excel file (.xlsx or .xls) to preview.";
                return View(new ManualBillPaymentUploadVm());
            }

            try
            {
                System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                using var memoryStream = new MemoryStream();
                await model.File.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                using var reader = ExcelReaderFactory.CreateReader(memoryStream);
                var dataSet = reader.AsDataSet();
                if (dataSet == null || dataSet.Tables.Count == 0)
                {
                    TempData["ErrorMessage"] = "No worksheets found in uploaded file.";
                    return View(new ManualBillPaymentUploadVm());
                }

                DataTable table = dataSet.Tables[0];
                if (table.Rows.Count < 2)
                {
                    TempData["ErrorMessage"] = "Uploaded Excel file has no data rows.";
                    return View(new ManualBillPaymentUploadVm());
                }

                int headerRowIdx = 0;
                for (int r = 0; r < Math.Min(table.Rows.Count, 5); r++)
                {
                    bool found = false;
                    for (int c = 0; c < table.Columns.Count; c++)
                    {
                        string val = table.Rows[r][c]?.ToString()?.ToLower() ?? "";
                        if (val.Contains("bill") || val.Contains("invoice") || val.Contains("bank") || val.Contains("received"))
                        {
                            headerRowIdx = r;
                            found = true;
                            break;
                        }
                    }
                    if (found) break;
                }

                DataRow hRow = table.Rows[headerRowIdx];
                int colBill = -1, colRef = -1, colDate = -1, colAmt = -1;
                int colTds = -1, colGst = -1, colRec = -1, colDed = -1;

                for (int c = 0; c < table.Columns.Count; c++)
                {
                    string h = hRow[c]?.ToString()?.Trim().ToLower() ?? "";
                    if (h.Contains("bill") || h.Contains("invoice")) colBill = c;
                    else if (h.Contains("ref") || h.Contains("utr") || h.Contains("bank") || h.Contains("doc")) colRef = c;
                    else if (h.Contains("date") || h.Contains("value")) colDate = c;
                    else if (h == "amount" || (h.Contains("amount") && !h.Contains("rec") && !h.Contains("paid") && !h.Contains("net") && !h.Contains("gst"))) colAmt = c;
                    else if (h.Contains("tds")) colTds = c;
                    else if (h.Contains("gst")) colGst = c;
                    else if (h.Contains("received") || h == "paid" || h.Contains("rec") || h.Contains("net")) colRec = c;
                    else if (h.Contains("ded") || h.Contains("short")) colDed = c;
                }

                if (colBill == -1)
                {
                    TempData["ErrorMessage"] = "Could not identify 'Bill Number' column in uploaded Excel file.";
                    return View(new ManualBillPaymentUploadVm());
                }

                var activeBills = await _context.TblManualBills
                    .Include(b => b.Factory)
                    .Include(b => b.Payments)
                    .Where(b => b.IsActive)
                    .AsNoTracking()
                    .ToListAsync();

                var previewVm = new ManualBillPaymentUploadVm
                {
                    IsPreview = true,
                    FileName = Path.GetFileName(model.File.FileName)
                };

                var validRows = new List<ManualBillPreviewRow>();
                var batchCandidates = new List<InBatchManualPaymentCandidate>();

                for (int r = headerRowIdx + 1; r < table.Rows.Count; r++)
                {
                    DataRow row = table.Rows[r];
                    if (row.ItemArray.All(v => v == null || string.IsNullOrWhiteSpace(v.ToString()))) continue;
                    previewVm.TotalScanned++;

                    string rawBillNum = row[colBill]?.ToString()?.Trim() ?? "";
                    if (rawBillNum.EndsWith(".0")) rawBillNum = rawBillNum.Substring(0, rawBillNum.Length - 2);

                    string bankRef = colRef >= 0 ? (row[colRef]?.ToString()?.Trim() ?? "") : "";
                    if (bankRef.EndsWith(".0")) bankRef = bankRef.Substring(0, bankRef.Length - 2);

                    DateTime? pDate = colDate >= 0 ? ParseDateValue(row[colDate]) : null;
                    decimal amt = colAmt >= 0 ? ParseDecimalValue(row[colAmt]) : 0;
                    decimal tds = colTds >= 0 ? ParseDecimalValue(row[colTds]) : 0;
                    decimal gst = colGst >= 0 ? ParseDecimalValue(row[colGst]) : 0;
                    decimal rec = colRec >= 0 ? ParseDecimalValue(row[colRec]) : 0;
                    decimal ded = colDed >= 0 ? ParseDecimalValue(row[colDed]) : 0;

                    var match = MatchManualBill(activeBills, rawBillNum);
                    if (match.Status == "Ambiguous" || match.Status != "Matched" || match.Bill == null)
                    {
                        previewVm.ProcessedItems.Add(new ManualBillPaymentUploadItem
                        {
                            RowNumber = r + 1,
                            BillNum = rawBillNum,
                            BankRefNo = bankRef,
                            PaymentDate = pDate,
                            Amount = amt,
                            Received = rec,
                            Tds = tds,
                            Gst = gst,
                            Deduction = ded,
                            Status = match.Status == "Ambiguous" ? "Ambiguous" : "Unmatched",
                            Message = match.Message,
                            DuplicateSeverity = 2
                        });
                        previewVm.TotalErrors++;
                        continue;
                    }

                    if (rec <= 0)
                    {
                        previewVm.ProcessedItems.Add(new ManualBillPaymentUploadItem
                        {
                            RowNumber = r + 1,
                            ManualBillID = match.Bill.ManualBillID,
                            BillNum = match.Bill.BillNum,
                            FactoryName = match.Bill.Factory?.FactoryName ?? $"Factory {match.Bill.FID}",
                            BankRefNo = bankRef,
                            PaymentDate = pDate,
                            Amount = amt,
                            Received = rec,
                            Tds = tds,
                            Gst = gst,
                            Deduction = ded,
                            Status = "Error",
                            Message = "Received amount must be greater than zero.",
                            DuplicateSeverity = 2
                        });
                        previewVm.TotalErrors++;
                        continue;
                    }

                    var bill = match.Bill;
                    DateTime effectiveDate = pDate ?? DateTime.Today;
                    var existingConfirmed = bill.Payments.Where(p => p.IsConfirmed).ToList();
                    decimal existingSettled = existingConfirmed.Sum(p => p.PaymentReceivedAmount + p.TDSAmount + p.ShortageDeduction);
                    var priorForBill = batchCandidates.Where(c => c.ManualBillID == bill.ManualBillID).ToList();

                    var dupOutcome = PaymentDuplicateCheckService.EvaluateManualBillPayment(
                        bill, existingConfirmed, priorForBill, bankRef, effectiveDate, rec, tds, ded);

                    string status;
                    string message;
                    if (dupOutcome.Severity == DuplicateCheckSeverity.HardBlock)
                    {
                        status = "BlockedDuplicate";
                        message = dupOutcome.Message;
                        previewVm.TotalSkippedDuplicates++;
                    }
                    else if (dupOutcome.Severity == DuplicateCheckSeverity.WarningCanOverride)
                    {
                        status = "WarningCanOverride";
                        message = dupOutcome.Message + " Confirm checkbox + remark required to import as separate instalment.";
                        previewVm.TotalWarnings++;
                    }
                    else
                    {
                        status = "Ready";
                        message = "Matched & ready to import.";
                        previewVm.TotalReady++;
                    }

                    string factoryName = bill.Factory?.FactoryName ?? $"Factory {bill.FID}";
                    decimal effAmt = amt > 0 ? amt : bill.ActualAmount;
                    decimal effGst = gst > 0 ? gst : bill.GstAmount;

                    previewVm.ProcessedItems.Add(new ManualBillPaymentUploadItem
                    {
                        RowNumber = r + 1,
                        ManualBillID = bill.ManualBillID,
                        BillNum = bill.BillNum,
                        FactoryName = factoryName,
                        BankRefNo = bankRef,
                        PaymentDate = effectiveDate,
                        BillActualAmount = bill.ActualAmount,
                        ExistingSettledAmount = existingSettled,
                        Amount = effAmt,
                        Received = rec,
                        Tds = tds,
                        Gst = effGst,
                        Deduction = ded,
                        Status = status,
                        Message = message,
                        DuplicateSeverity = (int)dupOutcome.Severity,
                        DuplicateCategory = dupOutcome.Category
                    });

                    if (dupOutcome.Severity != DuplicateCheckSeverity.HardBlock)
                    {
                        validRows.Add(new ManualBillPreviewRow(
                            r + 1, bill.ManualBillID, bill.BillNum, factoryName,
                            string.IsNullOrWhiteSpace(bankRef) ? null : bankRef,
                            effectiveDate, bill.ActualAmount, existingSettled,
                            effAmt, rec, tds, effGst, ded,
                            (int)dupOutcome.Severity, dupOutcome.Category, status, message));

                        batchCandidates.Add(new InBatchManualPaymentCandidate
                        {
                            RowNumber = r + 1,
                            ManualBillID = bill.ManualBillID,
                            BankRefNo = bankRef,
                            PaymentDate = effectiveDate,
                            Received = rec,
                            Tds = tds,
                            Deduction = ded
                        });
                    }
                }

                string batchToken = Guid.NewGuid().ToString("N");
                string ownerKey = PaymentSessionHelper.EnsurePreviewOwnerKey(HttpContext);
                var batch = new ManualBillPreviewBatch(
                    batchToken,
                    ownerKey,
                    previewVm.FileName ?? "UploadedPayments.xlsx",
                    DateTime.UtcNow,
                    validRows,
                    previewVm.ProcessedItems,
                    previewVm.TotalScanned);

                _cache.Set($"ManualPayPreview_{batchToken}", batch, new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(20)
                });

                previewVm.BatchToken = batchToken;
                return View(previewVm);
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Failed to preview Excel payment upload: {ex.Message}";
                return View(new ManualBillPaymentUploadVm());
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmUploadPayment(ManualBillPaymentConfirmVm confirmModel)
        {
            if (string.IsNullOrWhiteSpace(confirmModel.BatchToken))
            {
                TempData["ErrorMessage"] = "Missing or invalid preview batch token. Please upload the Excel file again.";
                return RedirectToAction(nameof(UploadPayment));
            }

            string cacheKey = $"ManualPayPreview_{confirmModel.BatchToken.Trim()}";
            if (!_cache.TryGetValue<ManualBillPreviewBatch>(cacheKey, out var batch) || batch == null)
            {
                TempData["ErrorMessage"] = "Preview session has expired or was already confirmed. Please upload the Excel file again.";
                return RedirectToAction(nameof(UploadPayment));
            }

            // One-time token consumption + user/session ownership validation
            string currentOwner = PaymentSessionHelper.GetPreviewOwnerKey(HttpContext);
            if (!string.Equals(batch.OwnerKey, currentOwner, StringComparison.Ordinal))
            {
                TempData["ErrorMessage"] = "Preview batch ownership mismatch. Confirmation denied.";
                return RedirectToAction(nameof(UploadPayment));
            }
            _cache.Remove(cacheKey);

            var selectedSet = (confirmModel.SelectedRowNumbers ?? new List<int>()).ToHashSet();
            var overrideSet = (confirmModel.OverrideConfirmedRowNumbers ?? new List<int>()).ToHashSet();
            var overrideRemarks = confirmModel.OverrideRemarks ?? new Dictionary<int, string>();

            var resultVm = new ManualBillPaymentUploadVm
            {
                IsProcessed = true,
                FileName = batch.FileName,
                TotalScanned = batch.TotalScanned
            };

            // Preserve non-selectable rows in final report
            foreach (var d in batch.AllDisplayItems.Where(x => !x.CanSelect))
            {
                if (d.Status == "BlockedDuplicate") resultVm.TotalSkippedDuplicates++;
                else resultVm.TotalErrors++;
                resultVm.ProcessedItems.Add(d);
            }

            string userName = PaymentSessionHelper.GetCurrentUserName(HttpContext);
            DateTime now = DateTime.Now;
            var strategy = _context.Database.CreateExecutionStrategy();

            await strategy.ExecuteAsync(async () =>
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var committedInTx = new List<InBatchManualPaymentCandidate>();

                    foreach (var row in batch.ValidRows)
                    {
                        if (!selectedSet.Contains(row.RowNumber))
                        {
                            resultVm.ProcessedItems.Add(new ManualBillPaymentUploadItem
                            {
                                RowNumber = row.RowNumber,
                                ManualBillID = row.ManualBillID,
                                BillNum = row.BillNum,
                                FactoryName = row.FactoryName,
                                BankRefNo = row.BankRefNo,
                                PaymentDate = row.PaymentDate,
                                Amount = row.Amount,
                                Received = row.Received,
                                Tds = row.Tds,
                                Gst = row.Gst,
                                Deduction = row.Deduction,
                                Status = "SkippedDuplicate",
                                Message = "Deselected by user during preview confirmation."
                            });
                            resultVm.TotalSkippedDuplicates++;
                            continue;
                        }

                        var bill = await _context.TblManualBills
                            .Include(b => b.Payments)
                            .FirstOrDefaultAsync(b => b.ManualBillID == row.ManualBillID && b.IsActive);

                        if (bill == null)
                        {
                            resultVm.ProcessedItems.Add(new ManualBillPaymentUploadItem
                            {
                                RowNumber = row.RowNumber,
                                BillNum = row.BillNum,
                                Status = "Unmatched",
                                Message = "Bill is no longer active at commit time."
                            });
                            resultVm.TotalErrors++;
                            continue;
                        }

                        // Commit-time duplicate revalidation against live DB + earlier rows in this commit
                        var existingConfirmed = bill.Payments.Where(p => p.IsConfirmed).ToList();
                        var priorInTx = committedInTx.Where(c => c.ManualBillID == bill.ManualBillID).ToList();
                        var recheck = PaymentDuplicateCheckService.EvaluateManualBillPayment(
                            bill, existingConfirmed, priorInTx, row.BankRefNo, row.PaymentDate, row.Received, row.Tds, row.Deduction);

                        if (recheck.Severity == DuplicateCheckSeverity.HardBlock)
                        {
                            resultVm.ProcessedItems.Add(new ManualBillPaymentUploadItem
                            {
                                RowNumber = row.RowNumber,
                                ManualBillID = row.ManualBillID,
                                BillNum = row.BillNum,
                                BankRefNo = row.BankRefNo,
                                PaymentDate = row.PaymentDate,
                                Amount = row.Amount,
                                Received = row.Received,
                                Tds = row.Tds,
                                Gst = row.Gst,
                                Deduction = row.Deduction,
                                Status = "SkippedDuplicate",
                                Message = recheck.Message
                            });
                            resultVm.TotalSkippedDuplicates++;
                            continue;
                        }

                        string? instalmentRemark = null;
                        if (recheck.Severity == DuplicateCheckSeverity.WarningCanOverride)
                        {
                            overrideRemarks.TryGetValue(row.RowNumber, out instalmentRemark);
                            if (!overrideSet.Contains(row.RowNumber) || string.IsNullOrWhiteSpace(instalmentRemark))
                            {
                                resultVm.ProcessedItems.Add(new ManualBillPaymentUploadItem
                                {
                                    RowNumber = row.RowNumber,
                                    ManualBillID = row.ManualBillID,
                                    BillNum = row.BillNum,
                                    BankRefNo = row.BankRefNo,
                                    PaymentDate = row.PaymentDate,
                                    Amount = row.Amount,
                                    Received = row.Received,
                                    Tds = row.Tds,
                                    Gst = row.Gst,
                                    Deduction = row.Deduction,
                                    Status = "SkippedDuplicate",
                                    Message = $"Skipped: {recheck.Message} (Explicit confirmation + remark required)."
                                });
                                resultVm.TotalSkippedDuplicates++;
                                continue;
                            }
                        }

                        int? pid = null;
                        if (!string.IsNullOrWhiteSpace(row.BankRefNo))
                        {
                            var existingP = await _context.PaymentTables.FirstOrDefaultAsync(p => p.DocNumber == row.BankRefNo);
                            if (existingP != null)
                            {
                                pid = existingP.PId;
                            }
                            else
                            {
                                var pt = new PaymentTable
                                {
                                    PayRecDate = row.PaymentDate,
                                    DocNumber = row.BankRefNo,
                                    Shortage = (double)row.Deduction
                                };
                                _context.PaymentTables.Add(pt);
                                await _context.SaveChangesAsync();
                                pid = pt.PId;
                            }
                        }

                        string finalRemarks = string.IsNullOrWhiteSpace(instalmentRemark)
                            ? batch.FileName
                            : $"{batch.FileName} | Instalment Confirmed: {instalmentRemark.Trim()}";

                        int newPaymentId;
                        var dbConn = _context.Database.GetDbConnection();
                        if (dbConn.State != ConnectionState.Open)
                        {
                            await dbConn.OpenAsync();
                        }
                        using (var cmd = dbConn.CreateCommand())
                        {
                            cmd.Transaction = transaction.GetDbTransaction();
                            cmd.CommandText = @"
                                INSERT INTO dbo.TblManualBillPayments (
                                    ManualBillID, PId, PaymentReference, PaymentReceivedDate, PaymentReceivedAmount,
                                    TDSAmount, ShortageDeduction, IsConfirmed, Source, Remarks, CreatedDate, CreatedBy
                                ) VALUES (
                                    @ManualBillID, @PId, @PaymentReference, @PaymentReceivedDate, @PaymentReceivedAmount,
                                    @TDSAmount, @ShortageDeduction, 1, 'ExcelUpload', @Remarks, @CreatedDate, @CreatedBy
                                );
                                SELECT TOP 1 ManualPaymentID
                                FROM dbo.TblManualBillPayments
                                WHERE ManualBillID = @ManualBillID
                                ORDER BY ManualPaymentID DESC;";

                            void AddParam(string name, object? val)
                            {
                                var p = cmd.CreateParameter();
                                p.ParameterName = name;
                                p.Value = val ?? DBNull.Value;
                                cmd.Parameters.Add(p);
                            }

                            AddParam("@ManualBillID", bill.ManualBillID);
                            AddParam("@PId", pid);
                            AddParam("@PaymentReference", row.BankRefNo);
                            AddParam("@PaymentReceivedDate", row.PaymentDate);
                            AddParam("@PaymentReceivedAmount", row.Received);
                            AddParam("@TDSAmount", row.Tds);
                            AddParam("@ShortageDeduction", row.Deduction);
                            AddParam("@Remarks", finalRemarks);
                            AddParam("@CreatedDate", now);
                            AddParam("@CreatedBy", userName);

                            object? scalar = await cmd.ExecuteScalarAsync();
                            newPaymentId = Convert.ToInt32(scalar);
                        }

                        PaymentAuditService.AddManualPaymentAudit(
                            _context,
                            bill.ManualBillID,
                            "PAYMENT_ADDED",
                            null,
                            new
                            {
                                ManualPaymentID = newPaymentId,
                                PId = pid,
                                PaymentReceivedDate = row.PaymentDate,
                                PaymentReceivedAmount = row.Received,
                                PaymentReference = row.BankRefNo,
                                TDSAmount = row.Tds,
                                ShortageDeduction = row.Deduction,
                                Source = "ExcelUpload",
                                Remarks = finalRemarks,
                                BatchToken = batch.BatchToken
                            },
                            userName,
                            now);

                        await _context.SaveChangesAsync();

                        committedInTx.Add(new InBatchManualPaymentCandidate
                        {
                            RowNumber = row.RowNumber,
                            ManualBillID = bill.ManualBillID,
                            BankRefNo = row.BankRefNo,
                            PaymentDate = row.PaymentDate,
                            Received = row.Received,
                            Tds = row.Tds,
                            Deduction = row.Deduction
                        });

                        resultVm.ProcessedItems.Add(new ManualBillPaymentUploadItem
                        {
                            RowNumber = row.RowNumber,
                            ManualBillID = bill.ManualBillID,
                            BillNum = row.BillNum,
                            FactoryName = row.FactoryName,
                            BankRefNo = row.BankRefNo,
                            PaymentDate = row.PaymentDate,
                            Amount = row.Amount,
                            Received = row.Received,
                            Tds = row.Tds,
                            Gst = row.Gst,
                            Deduction = row.Deduction,
                            Status = "Recorded",
                            Message = $"Payment of ₹{row.Received:N2} recorded (ManualPaymentID: {newPaymentId})."
                        });
                        resultVm.TotalRecorded++;
                    }

                    await transaction.CommitAsync();
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            });

            resultVm.ProcessedItems = resultVm.ProcessedItems.OrderBy(i => i.RowNumber).ToList();
            TempData["SuccessMessage"] = $"Confirmed batch '{batch.FileName}': {resultVm.TotalRecorded} recorded, {resultVm.TotalSkippedDuplicates} skipped, {resultVm.TotalErrors} error(s).";
            return View("UploadPayment", resultVm);
        }

        // =========================================================================
        // 10. RECORD GST RECEIVED FOR MANUAL BILL (GET & POST)
        // =========================================================================
        [HttpGet]
        public async Task<IActionResult> RecordGst(string? billNum)
        {
            var vm = new ManualBillGstRecordVm();
            if (!string.IsNullOrWhiteSpace(billNum))
            {
                vm.SingleBillNum = billNum.Trim();
                var matchResult = await FindActiveManualBillAsync(billNum);
                if (matchResult.Status == "Matched" && matchResult.Bill != null)
                {
                    vm.SingleBillNum = matchResult.Bill.BillNum;
                    vm.SingleGstAmount = matchResult.Bill.GstAmount;
                    if (matchResult.Bill.GstDate.HasValue)
                    {
                        vm.SingleGstReceivedDate = matchResult.Bill.GstDate.Value;
                    }
                }
            }
            return View(vm);
        }

        [HttpPost]
        public async Task<IActionResult> RecordGst(ManualBillGstRecordVm model)
        {
            model.IsProcessed = true;
            string userName = User?.Identity?.Name ?? "Admin";

            // Case 1: Batch Excel File Upload
            if (model.File != null && model.File.Length > 0)
            {
                try
                {
                    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                    using var memoryStream = new MemoryStream();
                    await model.File.CopyToAsync(memoryStream);
                    memoryStream.Position = 0;

                    using var reader = ExcelReaderFactory.CreateReader(memoryStream);
                    var dataSet = reader.AsDataSet();
                    if (dataSet == null || dataSet.Tables.Count == 0)
                    {
                        TempData["ErrorMessage"] = "No worksheets found in uploaded file.";
                        return View(model);
                    }

                    DataTable table = dataSet.Tables[0];
                    if (table.Rows.Count < 2)
                    {
                        TempData["ErrorMessage"] = "Uploaded Excel file has no data rows.";
                        return View(model);
                    }

                    int headerRowIdx = 0;
                    for (int r = 0; r < Math.Min(table.Rows.Count, 5); r++)
                    {
                        for (int c = 0; c < table.Columns.Count; c++)
                        {
                            string val = table.Rows[r][c]?.ToString()?.ToLower() ?? "";
                            if (val.Contains("bill") || val.Contains("gst") || val.Contains("date") || val.Contains("amount"))
                            {
                                headerRowIdx = r;
                                break;
                            }
                        }
                    }

                    DataRow hRow = table.Rows[headerRowIdx];
                    int colBill = -1, colDate = -1, colAmt = -1;

                    for (int c = 0; c < table.Columns.Count; c++)
                    {
                        string h = hRow[c]?.ToString()?.Trim().ToLower() ?? "";
                        if (h.Contains("bill") || h.Contains("invoice")) colBill = c;
                        else if (h.Contains("recvd") || h.Contains("receive") || h.Contains("gst date") || (h.Contains("date") && !h.Contains("bill date"))) colDate = c;
                        else if (h.Contains("gst") || h.Contains("amount")) colAmt = c;
                    }

                    if (colDate == -1)
                    {
                        for (int c = 0; c < table.Columns.Count; c++)
                        {
                            string h = hRow[c]?.ToString()?.Trim().ToLower() ?? "";
                            if (h.Contains("date")) { colDate = c; break; }
                        }
                    }

                    var activeBills = await _context.TblManualBills.Where(b => b.IsActive).ToListAsync();

                    for (int r = headerRowIdx + 1; r < table.Rows.Count; r++)
                    {
                        DataRow row = table.Rows[r];
                        if (row.ItemArray.All(v => v == null || string.IsNullOrWhiteSpace(v.ToString()))) continue;
                        model.TotalScanned++;

                        string rawBillNum = colBill >= 0 ? (row[colBill]?.ToString()?.Trim() ?? "") : "";
                        if (rawBillNum.EndsWith(".0")) rawBillNum = rawBillNum.Substring(0, rawBillNum.Length - 2);
                        string normBill = NormalizeBillNumber(rawBillNum);

                        DateTime? rcvdDate = colDate >= 0 ? ParseDateValue(row[colDate]) : null;
                        decimal inputGst = colAmt >= 0 ? ParseDecimalValue(row[colAmt]) : 0;

                        TblManualBill? bill = null;
                        string matchStatus = "Unmatched";
                        string matchMessage = "";

                        if (!string.IsNullOrWhiteSpace(rawBillNum))
                        {
                            var match = MatchManualBill(activeBills, rawBillNum);
                            matchStatus = match.Status;
                            matchMessage = match.Message;
                            if (match.Status == "Matched")
                            {
                                bill = match.Bill;
                            }
                        }
                        else if (inputGst > 0)
                        {
                            var gstMatches = activeBills.Where(b =>
                                (int)Math.Round((double)b.GstAmount) == (int)Math.Round((double)inputGst) ||
                                Math.Abs(b.GstAmount - inputGst) < 1.00m
                            ).ToList();

                            if (gstMatches.Count == 1)
                            {
                                bill = gstMatches[0];
                                matchStatus = "Matched";
                            }
                            else if (gstMatches.Count > 1)
                            {
                                matchStatus = "Ambiguous";
                                matchMessage = $"Multiple active manual bills ({string.Join(", ", gstMatches.Select(m => m.BillNum))}) match GST amount ₹{inputGst:N2}. Ambiguous match; bill was not updated.";
                            }
                            else
                            {
                                matchStatus = "Unmatched";
                                matchMessage = $"No active manual bill found with GST amount ₹{inputGst:N2}.";
                            }
                        }

                        if (matchStatus == "Ambiguous")
                        {
                            model.ProcessedItems.Add(new ManualBillGstRecordItem
                            {
                                RowNumber = r + 1,
                                BillNum = string.IsNullOrWhiteSpace(rawBillNum) ? "(Unknown)" : rawBillNum,
                                GstReceivedDate = rcvdDate,
                                GstAmountVerified = inputGst,
                                BillGstAmount = null,
                                Status = "Ambiguous",
                                Message = matchMessage
                            });
                            model.TotalMismatches++;
                            continue;
                        }

                        if (bill == null)
                        {
                            model.ProcessedItems.Add(new ManualBillGstRecordItem
                            {
                                RowNumber = r + 1,
                                BillNum = string.IsNullOrWhiteSpace(rawBillNum) ? "(Unknown)" : rawBillNum,
                                GstReceivedDate = rcvdDate,
                                GstAmountVerified = inputGst,
                                BillGstAmount = null,
                                Status = "Unmatched",
                                Message = !string.IsNullOrWhiteSpace(matchMessage) ? matchMessage : $"No matching active manual bill found for Bill '{rawBillNum}' / GST ₹{inputGst:N2}."
                            });
                            model.TotalMismatches++;
                            continue;
                        }

                        if (!rcvdDate.HasValue)
                        {
                            model.ProcessedItems.Add(new ManualBillGstRecordItem
                            {
                                RowNumber = r + 1,
                                BillNum = bill.BillNum,
                                GstReceivedDate = null,
                                GstAmountVerified = inputGst,
                                BillGstAmount = bill.GstAmount,
                                Status = "Error",
                                Message = "Invalid or missing GST Received Date in Excel."
                            });
                            model.TotalMismatches++;
                            continue;
                        }

                        // Verify GST Amount (ignoring decimal differences)
                        bool isMatch = (int)Math.Round((double)inputGst) == (int)Math.Round((double)bill.GstAmount) ||
                                      (int)inputGst == (int)bill.GstAmount ||
                                      Math.Abs(inputGst - bill.GstAmount) < 1.00m;

                        if (!isMatch)
                        {
                            model.ProcessedItems.Add(new ManualBillGstRecordItem
                            {
                                RowNumber = r + 1,
                                BillNum = bill.BillNum,
                                GstReceivedDate = rcvdDate,
                                GstAmountVerified = inputGst,
                                BillGstAmount = bill.GstAmount,
                                Status = "Mismatch",
                                Message = $"GST Amount Mismatch: Provided ₹{inputGst:N2} vs Bill GST ₹{bill.GstAmount:N2} (Whole-rupee diff: ₹{Math.Abs((int)inputGst - (int)bill.GstAmount)})."
                            });
                            model.TotalMismatches++;
                            continue;
                        }

                        // Check if already set
                        if (bill.GstDate.HasValue && bill.GstDate.Value.Date == rcvdDate.Value.Date)
                        {
                            model.ProcessedItems.Add(new ManualBillGstRecordItem
                            {
                                RowNumber = r + 1,
                                BillNum = bill.BillNum,
                                GstReceivedDate = rcvdDate,
                                GstAmountVerified = inputGst,
                                BillGstAmount = bill.GstAmount,
                                Status = "AlreadyRecorded",
                                Message = $"GST Received Date already recorded as {rcvdDate:dd-MM-yyyy}."
                            });
                            model.TotalSkipped++;
                            continue;
                        }

                        // Record GST Received Date
                        var oldDate = bill.GstDate;
                        bill.GstDate = rcvdDate.Value;
                        bill.ModifiedDate = DateTime.Now;
                        bill.ModifiedBy = userName;

                        var audit = new TblManualBillAudit
                        {
                            ManualBillID = bill.ManualBillID,
                            ActionType = "GST_RECORDED",
                            OldValuesJson = JsonConvert.SerializeObject(new { GstDate = oldDate }),
                            NewValuesJson = JsonConvert.SerializeObject(new
                            {
                                BillNum = bill.BillNum,
                                GstReceivedDate = rcvdDate.Value,
                                GstAmountVerified = inputGst,
                                BillGstAmount = bill.GstAmount,
                                Remarks = model.File.FileName
                            }),
                            ChangedBy = userName,
                            ChangedDate = DateTime.Now
                        };
                        _context.TblManualBillAudits.Add(audit);
                        await _context.SaveChangesAsync();

                        model.ProcessedItems.Add(new ManualBillGstRecordItem
                        {
                            RowNumber = r + 1,
                            BillNum = bill.BillNum,
                            GstReceivedDate = rcvdDate,
                            GstAmountVerified = inputGst,
                            BillGstAmount = bill.GstAmount,
                            Status = "Recorded",
                            Message = $"GST Received Date recorded successfully as {rcvdDate:dd-MM-yyyy} (GST: ₹{bill.GstAmount:N2})."
                        });
                        model.TotalRecorded++;
                    }

                    TempData["SuccessMessage"] = $"GST Received file processed: {model.TotalRecorded} recorded, {model.TotalSkipped} already set, {model.TotalMismatches} error(s).";
                    return View(model);
                }
                catch (Exception ex)
                {
                    TempData["ErrorMessage"] = $"Failed to process GST Received file: {ex.Message}";
                    return View(model);
                }
            }

            // Case 2: Single Bill GST Received Entry
            if (!string.IsNullOrWhiteSpace(model.SingleBillNum))
            {
                model.TotalScanned = 1;
                var matchResult = await FindActiveManualBillAsync(model.SingleBillNum);
                if (matchResult.Status != "Matched" || matchResult.Bill == null)
                {
                    model.ProcessedItems.Add(new ManualBillGstRecordItem
                    {
                        RowNumber = 1,
                        BillNum = model.SingleBillNum,
                        GstReceivedDate = model.SingleGstReceivedDate,
                        GstAmountVerified = model.SingleGstAmount ?? 0,
                        BillGstAmount = null,
                        Status = matchResult.Status,
                        Message = matchResult.Message
                    });
                    model.TotalMismatches = 1;
                    TempData["ErrorMessage"] = matchResult.Message;
                    return View(model);
                }

                var bill = matchResult.Bill;

                decimal inputGst = model.SingleGstAmount ?? 0;
                DateTime rcvdDate = model.SingleGstReceivedDate ?? DateTime.Today;

                // Validate GST Amount (ignoring decimal differences)
                bool isMatch = (int)Math.Round((double)inputGst) == (int)Math.Round((double)bill.GstAmount) ||
                              (int)inputGst == (int)bill.GstAmount ||
                              Math.Abs(inputGst - bill.GstAmount) < 1.00m;

                if (!isMatch)
                {
                    model.ProcessedItems.Add(new ManualBillGstRecordItem
                    {
                        RowNumber = 1,
                        BillNum = bill.BillNum,
                        GstReceivedDate = rcvdDate,
                        GstAmountVerified = inputGst,
                        BillGstAmount = bill.GstAmount,
                        Status = "Mismatch",
                        Message = $"GST Amount Mismatch: Entered ₹{inputGst:N2} vs Bill GST ₹{bill.GstAmount:N2} (Whole-rupee diff: ₹{Math.Abs((int)inputGst - (int)bill.GstAmount)})."
                    });
                    model.TotalMismatches = 1;
                    TempData["ErrorMessage"] = $"GST Amount Mismatch: Entered ₹{inputGst:N2} does not match Bill GST ₹{bill.GstAmount:N2}.";
                    return View(model);
                }

                // Check if already set
                if (bill.GstDate.HasValue && bill.GstDate.Value.Date == rcvdDate.Date)
                {
                    model.ProcessedItems.Add(new ManualBillGstRecordItem
                    {
                        RowNumber = 1,
                        BillNum = bill.BillNum,
                        GstReceivedDate = rcvdDate,
                        GstAmountVerified = inputGst,
                        BillGstAmount = bill.GstAmount,
                        Status = "AlreadyRecorded",
                        Message = $"GST Received Date already recorded as {rcvdDate:dd-MM-yyyy}."
                    });
                    model.TotalSkipped = 1;
                    TempData["SuccessMessage"] = $"GST Received Date for '{bill.BillNum}' is already set to {rcvdDate:dd-MM-yyyy}.";
                    return View(model);
                }

                var oldDate = bill.GstDate;
                bill.GstDate = rcvdDate;
                bill.ModifiedDate = DateTime.Now;
                bill.ModifiedBy = userName;

                var audit = new TblManualBillAudit
                {
                    ManualBillID = bill.ManualBillID,
                    ActionType = "GST_RECORDED",
                    OldValuesJson = JsonConvert.SerializeObject(new { GstDate = oldDate }),
                    NewValuesJson = JsonConvert.SerializeObject(new
                    {
                        BillNum = bill.BillNum,
                        GstReceivedDate = rcvdDate,
                        GstAmountVerified = inputGst,
                        BillGstAmount = bill.GstAmount,
                        Remarks = model.SingleRemarks ?? "Manual GST Receipt Entry"
                    }),
                    ChangedBy = userName,
                    ChangedDate = DateTime.Now
                };
                _context.TblManualBillAudits.Add(audit);
                await _context.SaveChangesAsync();

                model.ProcessedItems.Add(new ManualBillGstRecordItem
                {
                    RowNumber = 1,
                    BillNum = bill.BillNum,
                    GstReceivedDate = rcvdDate,
                    GstAmountVerified = inputGst,
                    BillGstAmount = bill.GstAmount,
                    Status = "Recorded",
                    Message = $"GST Received Date recorded successfully as {rcvdDate:dd-MM-yyyy} (GST Amount: ₹{bill.GstAmount:N2})."
                });
                model.TotalRecorded = 1;

                TempData["SuccessMessage"] = $"GST Received Date recorded successfully for Manual Bill '{bill.BillNum}' as {rcvdDate:dd-MM-yyyy}.";
                return View(model);
            }

            TempData["ErrorMessage"] = "Please select a GST Excel file to upload or enter single bill details.";
            return View(model);
        }

        private static DateTime? ParseDateValue(object? val)
        {
            if (val == null || val == DBNull.Value) return null;
            if (val is DateTime dt) return dt;
            string s = val.ToString()?.Trim() ?? "";
            if (double.TryParse(s, out double d) && d > 1000)
            {
                try { return DateTime.FromOADate(d); } catch { }
            }
            string[] formats = { "dd/MM/yyyy", "dd-MM-yyyy", "dd.MM.yyyy", "yyyy-MM-dd", "d/M/yyyy", "d-M-yyyy" };
            if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
                return parsed;
            if (DateTime.TryParse(s, out DateTime stdParsed))
                return stdParsed;
            return null;
        }

        private static decimal ParseDecimalValue(object? val)
        {
            if (val == null || val == DBNull.Value) return 0;
            if (val is decimal dec) return dec;
            if (val is double d) return (decimal)d;
            if (val is int i) return i;
            if (val is long l) return l;
            string s = val.ToString()?.Trim().Replace(",", "") ?? "";
            if (decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal res))
                return res;
            return 0;
        }
    }
}
