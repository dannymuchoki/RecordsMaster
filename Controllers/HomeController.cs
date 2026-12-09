using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore; // For ToListAsync
using RecordsMaster.Data;
using RecordsMaster.Models;

namespace RecordsMaster.Controllers;

public class HomeController : Controller
{
    private readonly ILogger<HomeController> _logger;
    private readonly AppDbContext _context;

    public HomeController(ILogger<HomeController> logger, AppDbContext context)
    {
        _logger = logger;
        _context = context;
    }

    //public IActionResult Index()
     public async Task<IActionResult> Index()
        {

             var requestedRecordsQuery = _context.RecordItems
                .Include(r => r.CheckedOutTo)
                .Where(r => r.Requested);

            // Admins see every requested record. "User" and "Court Requestors" must only ever see records they themselves requested.
            if (!User.IsInRole("Admin"))
            {
                var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                requestedRecordsQuery = requestedRecordsQuery.Where(r => r.CheckedOutToId == userId);
            }

            var requestedRecords = await requestedRecordsQuery.ToListAsync();

            // The PasswordResetController sends messages to the index view.
            if (TempData.ContainsKey("PasswordResetMessage"))
            {
                ViewData["PasswordResetMessage"] = TempData["PasswordResetMessage"];
            }


            // in dotnet you can't just send two models into a view (like in Django). So this is how to show the admin user canceled records 
            var fiveDaysAgo = DateTime.UtcNow.AddDays(-5);
            var canceledRequests = await _context.CheckoutHistory
            .Include(c => c.RecordItem)
            .Where(c => EF.Functions.Like(c.DeliveryMessage, "Canceled by %@% on ____-__-__")
                        && c.ReturnedDate >= fiveDaysAgo)
            // Only show cancellations for records that are idle on the shelf: once a record is
            // requested again, checked out, expunged or shipped, the old cancellation is no longer relevant.
            .Where(c => !c.RecordItem!.Requested
                        && !c.RecordItem.CheckedOut
                        && !c.RecordItem.ReadyForPickup
                        && !c.RecordItem.Expunged
                        && !c.RecordItem.ShippedForDigitization
                        && c.RecordItem.CheckedOutToId == null)
            .ToListAsync();

            // So you have to do a View model. 
            var vm = new HomeIndexViewModel
            {
                RequestedRecords = requestedRecords,
                CanceledRequests = canceledRequests
            };

            return View("Index", vm);
        }
    

    public IActionResult Privacy()
    {
        return View();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}
