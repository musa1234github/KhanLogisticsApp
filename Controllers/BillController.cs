using KhanLogistics.Models.ViewModel;
using KhanLogistics.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;
using System.IO;

public class BillController : Controller
{
    private readonly TransportMgmtContext _context;

    public BillController(TransportMgmtContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public IActionResult ExportIndexExcel(int? factoryId, DateTime? startDate, DateTime? endDate)
    {
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        var billsQuery = _context.BillTables.AsQueryable();
        
        if (factoryId.HasValue)
        {
            billsQuery = billsQuery.Where(b => b.FID == factoryId.Value);
        }
        if (startDate.HasValue)
        {
            billsQuery = billsQuery.Where(b => b.GstDate >= startDate.Value);
        }
        if (endDate.HasValue)
        {
            billsQuery = billsQuery.Where(b => b.GstDate <= endDate.Value);
        }

        var bills = billsQuery.ToList();

        using (var package = new ExcelPackage())
        {
            var worksheet = package.Workbook.Worksheets.Add("Bills");
            worksheet.Cells[1, 1].Value = "Bill No";
            worksheet.Cells[1, 2].Value = "Bill Date";
            worksheet.Cells[1, 3].Value = "GST Amount";

            for (int i = 0; i < bills.Count; i++)
            {
                worksheet.Cells[i + 2, 1].Value = bills[i].BillNum;
                worksheet.Cells[i + 2, 2].Value = bills[i].BillDate?.ToString("yyyy-MM-dd");
                worksheet.Cells[i + 2, 3].Value = bills[i].Gst;
            }

            worksheet.Cells.AutoFitColumns();

            var stream = new MemoryStream();
            package.SaveAs(stream);
            var content = stream.ToArray();
            return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Bills_Export.xlsx");
        }
    }

    public IActionResult Index(int? factoryId, DateTime? startDate, DateTime? endDate)
    {
        var vendors = _context.TblFactories.ToList();
        var billsQuery = _context.BillTables.AsQueryable();
        
        if (factoryId.HasValue)
        {
            billsQuery = billsQuery.Where(b => b.FID == factoryId.Value);
        }
        if (startDate.HasValue)
        {
            billsQuery = billsQuery.Where(b => b.GstDate >= startDate.Value);
        }
        if (endDate.HasValue)
        {
            billsQuery = billsQuery.Where(b => b.GstDate <= endDate.Value);
        }

        var bills = billsQuery.ToList();

        var billViewModels = bills.Select(bill => new BillDispatchViewModel
        {
            FID = bill.FID,
            BillID = bill.BillID,
            BillDate = bill.BillDate,
            Gst = bill.Gst,
            BillNum = bill.BillNum,
            GstDate = bill.GstDate,
            BillType = bill.BillType,
            ActualAmount = bill.ActualAmount,
            Tds = bill.Tds,
            TotalValue = bill.TotalValue,
            FactoryName = vendors.FirstOrDefault(f => f.FID == bill.FID)?.FactoryName,
            Vendors = vendors.Select(vendor => new SelectListItem
            {
                Value = vendor.FID.ToString(),
                Text = vendor.FactoryName,
                Selected = vendor.FID == factoryId
            }).ToList()
        }).ToList();

        ViewBag.Factories = vendors.Select(v => new SelectListItem { Value = v.FID.ToString(), Text = v.FactoryName, Selected = v.FID == factoryId }).ToList();
        ViewBag.SelectedFactoryId = factoryId;
        ViewBag.StartDate = startDate?.ToString("yyyy-MM-dd");
        ViewBag.EndDate = endDate?.ToString("yyyy-MM-dd");

        return View("Index", billViewModels);
    }

    public async Task<IActionResult> Edit(int id)
    {
        var bill = await _context.BillTables.FindAsync(id);
        if (bill == null)
        {
            return NotFound();
        }

        return View(bill);
    }


    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, DateTime gstDate)
    {
        var existingBill = await _context.BillTables.FindAsync(id);
        if (existingBill == null)
        {
            return NotFound();
        }

        existingBill.GstDate = gstDate;

        _context.Entry(existingBill).Property(b => b.GstDate).IsModified = true;

        await _context.SaveChangesAsync();

        return RedirectToAction(nameof(Index));
    }




    private bool TblBillExists(int id)
    {
        return (_context.BillTables?.Any(e => e.BillID == id)).GetValueOrDefault();
    }

    private async Task<IEnumerable<SelectListItem>> GetFactorySelectList()
    {
        var factories = await _context.TblFactories.ToListAsync();
        return factories.Select(f => new SelectListItem
        {
            Value = f.FID.ToString(),
            Text = f.FactoryName
        }).AsEnumerable();
    }



    // Action to list all bills
    public ActionResult BillView(DateTime? startDate, DateTime? endDate, int? factoryId)
    {
        // Fetch the list of factories for the dropdown
        var factories = _context.TblFactories.ToList();

        // Build the query with filtering
        var billsQuery = _context.BillTables.AsQueryable();

        if (startDate.HasValue)
        {
            billsQuery = billsQuery.Where(b => b.BillDate >= startDate.Value);
        }

        if (endDate.HasValue)
        {
            billsQuery = billsQuery.Where(b => b.BillDate <= endDate.Value);
        }

        if (factoryId.HasValue)
        {
            billsQuery = billsQuery.Where(b => b.FID == factoryId.Value);
        }

        var vendors = _context.TblFactories.ToList();
        var bills = billsQuery.ToList();

        var billList = bills.Select(b => new BillDispatchViewModel
        {
            BillID = b.BillID,
            BillNum = b.BillNum,
            BillDate = b.BillDate,
            BillType = b.BillType,
            ActualAmount = b.ActualAmount,
            Tds = b.Tds,
            TotalValue = b.TotalValue,
            Gst = b.Gst,
            FactoryName = vendors.FirstOrDefault(f => f.FID == b.FID)?.FactoryName
        }).ToList();

        // Create a ViewModel to pass data to the view
        var viewModel = new BillViewModel
        {
            Bills = billList,
            Factories = factories,
            SelectedFactoryId = factoryId,
            StartDate = startDate,
            EndDate = endDate
        };

        return View(viewModel);
    }

   

    public ActionResult Details(int id)
    {
        var bill = _context.BillTables
                      .Include(b => b.tblDispatches)
                      .FirstOrDefault(b => b.BillID == id);

        if (bill == null)
        {
            return NotFound();
        }

        // Fetch the factory details manually
        var factory = _context.TblFactories.FirstOrDefault(f => f.FID == bill.FID);

        var viewModel = new BillDispatchViewModel
        {
            BillID = bill.BillID,
            BillNum = bill.BillNum,
            BillDate = bill.BillDate,
            BillType = bill.BillType,
            FactoryName = factory?.FactoryName, // Set the factory name here
            tblDispatches = bill.tblDispatches.Select(d => new DispatchViewModel
            {
                ChallanNo = d.ChallanNo,
                DispatchDate = Convert.ToDateTime(d.DispatchDate),
                Destination = d.Destination,
                DispatchQuantity = d.DispatchQuantity,
                UnitPrice = d.UnitPrice,
                FinalPrice = d.FinalPrice,
                VehicleNo = d.VehicleNo,
                Lr = d.Lr,
                DeliveryNum = d.DeliveryNum
            }).ToList()
        };

        return View(viewModel);
    }



    public IActionResult ExportToExcel(int id)
    {
        // Set the license context for EPPlus
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

        var bill = _context.BillTables
                      .Include(b => b.tblDispatches)
                      .FirstOrDefault(b => b.BillID == id);

        if (bill == null)
        {
            return NotFound();
        }

        var factory = _context.TblFactories.FirstOrDefault(f => f.FID == bill.FID);

        using var package = new ExcelPackage();
        var worksheet = package.Workbook.Worksheets.Add("Bill Details");

        worksheet.Cells[1, 1].Value = "Factory Name";
        worksheet.Cells[1, 2].Value = factory?.FactoryName ?? "N/A";

        worksheet.Cells[2, 1].Value = "Bill Number";
        worksheet.Cells[2, 2].Value = bill.BillNum;

        worksheet.Cells[3, 1].Value = "Bill Date";
        worksheet.Cells[3, 2].Value = bill.BillDate?.ToString("yyyy-MM-dd");

        worksheet.Cells[4, 1].Value = "Bill Type";
        worksheet.Cells[4, 2].Value = bill.BillType;

        worksheet.Cells[6, 1].Value = "Challan No";
        worksheet.Cells[6, 2].Value = "Dispatch Date";
        worksheet.Cells[6, 3].Value = "Destination";
        worksheet.Cells[6, 4].Value = "Dispatch Quantity";
        worksheet.Cells[6, 5].Value = "Unit Price";
        worksheet.Cells[6, 6].Value = "Final Price";
        worksheet.Cells[6, 7].Value = "Vehicle No";
        worksheet.Cells[6, 8].Value = "LR Number";
        worksheet.Cells[6, 9].Value = "Delivery Number";

        int row = 7;
        foreach (var dispatch in bill.tblDispatches)
        {
            worksheet.Cells[row, 1].Value = dispatch.ChallanNo;
            worksheet.Cells[row, 2].Value = Convert.ToDateTime(dispatch.DispatchDate).ToString("yyyy-MM-dd");
            worksheet.Cells[row, 3].Value = dispatch.Destination;
            worksheet.Cells[row, 4].Value = dispatch.DispatchQuantity;
            worksheet.Cells[row, 5].Value = dispatch.UnitPrice;
            worksheet.Cells[row, 6].Value = dispatch.FinalPrice;
            worksheet.Cells[row, 7].Value = dispatch.VehicleNo;
            worksheet.Cells[row, 8].Value = dispatch.Lr;
            worksheet.Cells[row, 9].Value = dispatch.DeliveryNum;
            row++;
        }

        var stream = new MemoryStream();
        package.SaveAs(stream);
        stream.Position = 0;

        var fileName = "BillDetails.xlsx";
        return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id)
    {
        var bill = await _context.BillTables
            .Include(b => b.tblDispatches)
            .FirstOrDefaultAsync(b => b.BillID == id);

        if (bill == null)
        {
            TempData["ErrorMessage"] = "The requested bill could not be found or has already been deleted.";
            return RedirectToAction(nameof(BillView));
        }

        // 1. FINANCIAL / PAYMENT INTEGRITY GUARD (Never delete bills with confirmed payments or TDS)
        bool hasConfirmedPayment = bill.PId.HasValue 
            || (bill.PaymentReceived.HasValue && bill.PaymentReceived.Value > 0)
            || (bill.Tds.HasValue && bill.Tds.Value > 0);

        if (hasConfirmedPayment)
        {
            TempData["ErrorMessage"] = $"Cannot delete Bill '{bill.BillNum}': Payment or TDS has already been recorded for this bill (Receipt ID: {bill.PId}, Payment: ₹{bill.PaymentReceived.GetValueOrDefault():N2}, TDS: ₹{bill.Tds.GetValueOrDefault():N2}). Accounting records cannot be removed.";
            return RedirectToAction(nameof(BillView));
        }

        // 2. TRANSACTIONAL SAFE DELETION WITH RESILIENT RETRY STRATEGY
        var strategy = _context.Database.CreateExecutionStrategy();
        bool success = false;
        string? errorMessage = null;
        int unlinkedChallanCount = 0;

        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                // A. Preserve linked challans: unlink from BillID while keeping all dispatch details intact
                var dispatches = await _context.TblDispatches.Where(d => d.BillID == id).ToListAsync();
                foreach (var dispatch in dispatches)
                {
                    dispatch.BillID = null;
                }
                unlinkedChallanCount = dispatches.Count;

                // B. Safely unlink from TblBillRegister (satisfies FK_TblBillRegister_BillTables)
                // Permanent bill register assignments cannot be deleted (enforced by trigger TR_TblBillRegister_PreventDelete).
                // Setting BillID to null frees the foreign key while preserving the permanent Book, Page, Serial, and BillNum audit record.
                var registerAssignments = await _context.TblBillRegisters.Where(r => r.BillID == id).ToListAsync();
                foreach (var assignment in registerAssignments)
                {
                    assignment.BillID = null;
                    var auditNote = $"Bill {bill.BillNum} deleted from Bill List on {DateTime.Now:dd-MM-yyyy HH:mm}";
                    assignment.Notes = string.IsNullOrWhiteSpace(assignment.Notes) 
                        ? auditNote 
                        : $"{assignment.Notes} | {auditNote}";
                }

                // C. Safely unlink from TblBillRegisterHistory (satisfies FK_TblBillRegisterHistory_BillTables)
                var registerHistories = await _context.TblBillRegisterHistories.Where(h => h.BillID == id).ToListAsync();
                foreach (var history in registerHistories)
                {
                    history.BillID = null;
                    var auditNote = $"Bill {bill.BillNum} deleted from Bill List on {DateTime.Now:dd-MM-yyyy HH:mm}";
                    history.Reason = string.IsNullOrWhiteSpace(history.Reason) 
                        ? auditNote 
                        : $"{history.Reason} | {auditNote}";
                }

                // D. Remove the Bill record from BillTables
                _context.BillTables.Remove(bill);

                // E. Persist changes and commit transaction atomically
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                success = true;
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                errorMessage = ex.Message;
                success = false;
            }
        });

        if (success)
        {
            TempData["SuccessMessage"] = $"Bill '{bill.BillNum}' was deleted successfully. {unlinkedChallanCount} linked challan(s) were preserved and returned to unbilled status.";
        }
        else
        {
            TempData["ErrorMessage"] = $"An error occurred while deleting Bill '{bill.BillNum}': {errorMessage}";
        }

        return RedirectToAction(nameof(BillView));
    }
}

