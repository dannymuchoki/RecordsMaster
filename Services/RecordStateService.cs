// The long-awaited RecordsMaster state machine
using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RecordsMaster.Data;
using RecordsMaster.Models;

namespace RecordsMaster.Services
{
    // A record can only be one of these things. 
    public enum RecordState
    {
        Available,
        Requested,
        ReadyForPickup,
        CheckedOut,
        Invalid
    }

    // When a state changes, it does these things. 
    public class RecordTransitionResult
    {
        public bool Succeeded { get; init; }
        public string Message { get; init; } = string.Empty;
        public RecordState? CurrentState { get; init; }

        public static RecordTransitionResult Success(
            string message, RecordState state) =>
            new()
            {
                Succeeded = true,
                Message = message,
                CurrentState = state
            };

        public static RecordTransitionResult Failure(
            string message, RecordState? state = null) =>
            new()
            {
                Succeeded = false,
                Message = message,
                CurrentState = state
            };
    }

    public interface IRecordStateService
    {
        Task<RecordTransitionResult> RequestRecordAsync(
            Guid id, string userId);

        Task<RecordTransitionResult> CancelRequestAsync(
            Guid id, string userId);

        Task<RecordTransitionResult> ReadyForPickupAsync(
            Guid id, string userId);

        Task<RecordTransitionResult> CheckoutAsync(
            Guid id, string userId,
            string? deliveryOption, string? deliveryMessage);

        Task<RecordTransitionResult> CheckInAsync(
            Guid id, string userId);

        Task<RecordTransitionResult> ReassignAsync(
            Guid id, string newUserId, string adminUserId);

        Task<RecordTransitionResult> ResetToAvailableAsync(
            Guid id, string adminUserId);
    }

    // State machine starts here. 
    public class RecordStateService : IRecordStateService
    {
        private readonly AppDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IEmailSender _emailSender;
        private readonly IConfiguration _config;
        private readonly ILogger<RecordStateService> _logger;

        private string? AdminEmail =>
            _config["Notification:NotificationMailbox"];

        public RecordStateService(
            AppDbContext context,
            UserManager<ApplicationUser> userManager,
            IEmailSender emailSender,
            IConfiguration config,
            ILogger<RecordStateService> logger)
        {
            _context = context;
            _userManager = userManager;
            _emailSender = emailSender;
            _config = config;
            _logger = logger;
        }

        private const string InvalidStateMessage =
            "Record has an invalid state. An admin must reset it before it can be used.";

        // Determine current state.
        // CheckedOutToId is part of the state: Requested, ReadyForPickup and CheckedOut all need
        // a user attached, and Available must have none. Anything else is Invalid, and the only
        // way out of Invalid is ResetToAvailableAsync.
        public static RecordState GetState(RecordItemModel record)
        {
            bool hasUser = !string.IsNullOrEmpty(record.CheckedOutToId);

            if (record.CheckedOut &&
                !record.Requested &&
                !record.ReadyForPickup &&
                hasUser)
                return RecordState.CheckedOut;

            if (!record.CheckedOut &&
                record.Requested &&
                record.ReadyForPickup &&
                hasUser)
                return RecordState.ReadyForPickup;

            if (!record.CheckedOut &&
                record.Requested &&
                !record.ReadyForPickup &&
                hasUser)
                return RecordState.Requested;

            if (!record.CheckedOut &&
                !record.Requested &&
                !record.ReadyForPickup &&
                !hasUser)
                return RecordState.Available;

            return RecordState.Invalid;
        }

        private Task<RecordItemModel?> FindRecordAsync(Guid id)
        {
            return _context.RecordItems
                .Include(r => r.CheckedOutTo)
                .FirstOrDefaultAsync(r => r.ID == id);
        }

        // Returns the user if they exist and are an admin, otherwise null.
        private async Task<ApplicationUser?> FindAdminAsync(string userId)
        {
            if (string.IsNullOrEmpty(userId))
                return null;

            var actor = await _userManager.FindByIdAsync(userId);

            return actor != null &&
                await _userManager.IsInRoleAsync(actor, "Admin")
                    ? actor
                    : null;
        }

        private async Task<bool> IsAdminAsync(string userId) =>
            await FindAdminAsync(userId) != null;

        // Closes every open checkout row for a record. Returns how many were closed.
        private async Task<int> CloseOpenCheckoutsAsync(
            Guid recordId, DateTime returnedOn)
        {
            var openRows = await _context.CheckoutHistory
                .Where(ch =>
                    ch.RecordItemId == recordId &&
                    ch.ReturnedDate == null)
                .ToListAsync();

            foreach (var row in openRows)
                row.ReturnedDate = returnedOn;

            return openRows.Count;
        }

        // Email bodies might be HTML, so user-supplied values  go through WebUtility.HtmlEncode. Subjects are plain text and are not encoded.
        private async Task NotifyAsync(
            string? recipient,
            string subject,
            string message)
        {
            if (string.IsNullOrWhiteSpace(recipient))
                return;

            try
            {
                await _emailSender.SendEmailAsync(
                    recipient, subject, message);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to send notification to {Recipient}",
                    recipient);
            }
        }

        // AVAILABLE -> REQUESTED
        public async Task<RecordTransitionResult> RequestRecordAsync(
            Guid id, string userId)
        {
            var record = await FindRecordAsync(id);

            if (record == null)
                return RecordTransitionResult.Failure("Record not found.");

            var state = GetState(record);

            if (record.Expunged)
                return RecordTransitionResult.Failure(
                    "Record has been expunged and cannot be requested.",
                    state);

            if (state != RecordState.Available)
                return RecordTransitionResult.Failure(
                    state == RecordState.CheckedOut
                        ? "Record is already checked out."
                        : "Record is not available for a new request.",
                    state);

            var user = await _userManager.FindByIdAsync(userId);

            if (user == null)
                return RecordTransitionResult.Failure(
                    "User could not be found.");

            record.Requested = true;
            record.ReadyForPickup = false;
            record.CheckedOut = false;
            record.CheckedOutToId = user.Id;
            record.CheckedOutTo = user;

            await _context.SaveChangesAsync();

            await NotifyAsync(
                AdminEmail,
                $"Record Request - {record.BarCode}",
                $@"
                <p><strong>Record:</strong> {WebUtility.HtmlEncode(record.BarCode)}</p>
                <p><strong>Requested by:</strong> {WebUtility.HtmlEncode(user.Email)}</p>
                <p><strong>Time (UTC):</strong> {DateTime.UtcNow}</p>
                <p>Check the RecordsMaster dashboard.</p>");

            return RecordTransitionResult.Success(
                "Record requested.", RecordState.Requested);
        }

        // REQUESTED / READY -> AVAILABLE
        // The user who made the request can cancel it. So can an admin, on the requester's behalf.
        public async Task<RecordTransitionResult> CancelRequestAsync(
            Guid id, string userId)
        {
            var record = await FindRecordAsync(id);

            if (record == null)
                return RecordTransitionResult.Failure("Record not found.");

            var state = GetState(record);

            if (state != RecordState.Requested &&
                state != RecordState.ReadyForPickup)
                return RecordTransitionResult.Failure(
                    "There is no active request to cancel.",
                    state);

            bool isRequester =
                !string.IsNullOrEmpty(userId) &&
                record.CheckedOutToId == userId;

            // Anyone other than the requester must be an admin.
            var cancelingAdmin = isRequester
                ? null
                : await FindAdminAsync(userId);

            if (!isRequester && cancelingAdmin == null)
                return RecordTransitionResult.Failure(
                    "Only the user who requested this record, or an admin, can cancel the request.",
                    state);

            var user = record.CheckedOutToId != null
                ? await _userManager.FindByIdAsync(record.CheckedOutToId)
                : null;

            var today = DateTime.UtcNow;

            // Both forms match the "Canceled by %@% on ____-__-__" pattern the dashboard looks for.
            var canceledBy = cancelingAdmin == null
                ? $"{user?.Email}"
                : $"admin {cancelingAdmin.Email} for user {user?.Email}";

            if (user != null)
            {
                _context.CheckoutHistory.Add(new CheckoutHistory
                {
                    RecordItemId = record.ID,
                    UserId = user.Id,
                    CheckedOutDate = today,
                    ReturnedDate = today,
                    DeliveryMessage =
                        $"Canceled by {canceledBy} on {today:yyyy-MM-dd}"
                });
            }

            record.Requested = false;
            record.ReadyForPickup = false;
            record.CheckedOut = false;
            record.CheckedOutToId = null;
            record.CheckedOutTo = null;

            await _context.SaveChangesAsync();

            await NotifyAsync(
                AdminEmail,
                $"CANCELED REQUEST: {user?.Email} - {record.BarCode}",
                $@"
                <h2>Canceled Request</h2>
                <p><strong>Record:</strong> {WebUtility.HtmlEncode(record.BarCode)}</p>
                <p><strong>Requested by:</strong> {WebUtility.HtmlEncode(user?.Email)}</p>
                <p><strong>Canceled by:</strong> {WebUtility.HtmlEncode(canceledBy)}</p>
                <p><strong>Time (UTC):</strong> {today}</p>
                <p>This request has been removed from the RecordsMaster dashboard.
                Please re-shelve it.</p>");

            // The requester did not do this themselves, so tell them.
            if (cancelingAdmin != null)
            {
                await NotifyAsync(
                    user?.Email,
                    $"Your request for record {record.BarCode} was canceled",
                    $@"
                    <p>An administrator canceled your request for this record.</p>
                    <p><strong>Record:</strong> {WebUtility.HtmlEncode(record.BarCode)}</p>
                    <p><strong>Time (UTC):</strong> {today}</p>
                    <p>You can request it again in RecordsMaster if you still need it.</p>");
            }

            return RecordTransitionResult.Success(
                "Request canceled.", RecordState.Available);
        }

        // REQUESTED -> READY FOR PICKUP
        // Only admins can mark a record ready for pickup.
        public async Task<RecordTransitionResult> ReadyForPickupAsync(
            Guid id, string userId)
        {
            var record = await FindRecordAsync(id);

            if (record == null)
                return RecordTransitionResult.Failure("Record not found.");

            var state = GetState(record);

            if (!await IsAdminAsync(userId))
                return RecordTransitionResult.Failure(
                    "Only an admin can mark a record ready for pickup.",
                    state);

            if (state != RecordState.Requested)
                return RecordTransitionResult.Failure(
                    "Record must have an active request before it can be marked ready.",
                    state);

            // The record is physically at the digitization vendor until its box is confirmed returned.
            if (record.ShippedForDigitization &&
                !record.ReturnedFromDigitization)
                return RecordTransitionResult.Failure(
                    "Record has been shipped for digitization and has not been returned, so it cannot be marked ready for pickup.",
                    state);

            if (record.CheckedOutToId == null)
                return RecordTransitionResult.Failure(
                    "No user associated with this request.", state);

            var user = await _userManager.FindByIdAsync(
                record.CheckedOutToId);

            if (user == null)
                return RecordTransitionResult.Failure(
                    "Requesting user could not be found.", state);

            record.Requested = true;
            record.ReadyForPickup = true;

            await _context.SaveChangesAsync();

            await NotifyAsync(
                user.Email,
                "You must check your record out in RecordsMaster",
                $@"
                <p>Your record is ready for checkout.</p>
                <p><strong>Record:</strong> {WebUtility.HtmlEncode(record.BarCode)}</p>
                <p><strong>Requested by:</strong> {WebUtility.HtmlEncode(user.Email)}</p>
                <p><strong>Time (UTC):</strong> {DateTime.UtcNow}</p>
                <p>Go to RecordsMaster to check out your record.</p>");

            return RecordTransitionResult.Success(
                "Record is ready for pickup.",
                RecordState.ReadyForPickup);
        }

        // READY -> CHECKED OUT
        // Only the user who requested the record can check it out, and only once an admin has marked it ready.
        public async Task<RecordTransitionResult> CheckoutAsync(
            Guid id,
            string userId,
            string? deliveryOption,
            
            string? deliveryMessage)
            
        {
            // A null or blank option means the user did not choose one. Ask for it.
            if (string.IsNullOrWhiteSpace(deliveryOption))
                return RecordTransitionResult.Failure(
                    "Please select a delivery option.");

            deliveryOption = deliveryOption.Trim().ToLowerInvariant();

            if (deliveryOption == "send" &&
                string.IsNullOrWhiteSpace(deliveryMessage))
                return RecordTransitionResult.Failure(
                    "Please enter a delivery address.");

            if (deliveryOption != "send" &&
                deliveryOption != "pickup")
                return RecordTransitionResult.Failure(
                    "Invalid delivery option.");

            var record = await FindRecordAsync(id);

            if (record == null)
                return RecordTransitionResult.Failure("Record not found.");

            var state = GetState(record);

            if (state == RecordState.CheckedOut)
                return RecordTransitionResult.Failure(
                    "Record is already checked out.", state);

            if (state == RecordState.Invalid)
                return RecordTransitionResult.Failure(
                    InvalidStateMessage, state);

            // A record can be marked expunged after it was requested.
            if (record.Expunged)
                return RecordTransitionResult.Failure(
                    "Record has been expunged and cannot be checked out.",
                    state);

            if (state == RecordState.Available)
                return RecordTransitionResult.Failure(
                    "Record must be requested before it can be checked out.",
                    state);

            if (string.IsNullOrEmpty(userId) ||
                record.CheckedOutToId != userId)
                return RecordTransitionResult.Failure(
                    "Only the user who requested this record can check it out.",
                    state);

            if (state != RecordState.ReadyForPickup)
                return RecordTransitionResult.Failure(
                    "Record is not ready for pickup yet. You will be notified when it is.",
                    state);

            var user = await _userManager.FindByIdAsync(userId);

            if (user == null)
                return RecordTransitionResult.Failure(
                    "User could not be found.");

            var now = DateTime.UtcNow;

            var resolvedMessage = deliveryOption == "send"
                ? deliveryMessage!.Trim()
                : $"{user.Email} will pick up the record";

            record.Requested = false;
            record.ReadyForPickup = false;
            record.CheckedOut = true;
            record.CheckedOutToId = user.Id;
            record.CheckedOutTo = user;

            _context.CheckoutHistory.Add(new CheckoutHistory
            {
                RecordItemId = record.ID,
                UserId = user.Id,
                CheckedOutDate = now,
                ReturnedDate = null,
                DeliveryMessage = resolvedMessage
            });

            await _context.SaveChangesAsync();

            var deliveryInfo =
                $"<p><strong>Delivery:</strong> {WebUtility.HtmlEncode(resolvedMessage)}</p>";

            var subject =
                $"Record {record.BarCode} checked out by {user.Email}";

            await NotifyAsync(
                AdminEmail,
                subject,
                $@"
                <p><strong>Record:</strong> {WebUtility.HtmlEncode(record.BarCode)}</p>
                <p><strong>Checked Out By:</strong> {WebUtility.HtmlEncode(user.Email)}</p>
                <p><strong>Time (UTC):</strong> {now}</p>
                {deliveryInfo}");

            await NotifyAsync(
                user.Email,
                subject,
                $@"
                <h1>Bring this with you</h1>
                <h2>This is your receipt</h2>
                <p><strong>Record:</strong> {WebUtility.HtmlEncode(record.BarCode)}</p>
                <p><strong>Checked Out By:</strong> {WebUtility.HtmlEncode(user.Email)}</p>
                <p><strong>Time (UTC):</strong> {now}</p>
                {deliveryInfo}");

            return RecordTransitionResult.Success(
                "Record successfully checked out. Bring this page to receive the record.",
                RecordState.CheckedOut);
        }

        // CHECKED OUT -> AVAILABLE
        // Only admins can check a record in.
        public async Task<RecordTransitionResult> CheckInAsync(
            Guid id, string userId)
        {
            var record = await FindRecordAsync(id);

            if (record == null)
                return RecordTransitionResult.Failure("Record not found.");

            var state = GetState(record);

            if (!await IsAdminAsync(userId))
                return RecordTransitionResult.Failure(
                    "Only an admin can check in a record.", state);

            if (state == RecordState.Invalid)
                return RecordTransitionResult.Failure(
                    InvalidStateMessage, state);

            if (state != RecordState.CheckedOut)
                return RecordTransitionResult.Failure(
                    "Record is not checked out, so it cannot be checked in.",
                    state);

            // GetState already treats a checked-out record with no user as Invalid.
            if (string.IsNullOrEmpty(record.CheckedOutToId))
                return RecordTransitionResult.Failure(
                    "Record is checked out but has no user assigned, so it cannot be checked in.",
                    state);

            var holderId = record.CheckedOutToId;
            var now = DateTime.UtcNow;

            // Close every open checkout for this record, not just the newest one.
            var closedRows = await CloseOpenCheckoutsAsync(id, now);

            // Imported records can be checked out with no history at all. Record the return anyway.
            if (closedRows == 0)
            {
                _context.CheckoutHistory.Add(new CheckoutHistory
                {
                    RecordItemId = record.ID,
                    UserId = holderId,
                    CheckedOutDate = now,
                    ReturnedDate = now,
                    DeliveryMessage =
                        $"Checked in on {now:yyyy-MM-dd}. No open checkout was on file."
                });
            }

            record.CheckedOut = false;
            record.Requested = false;
            record.ReadyForPickup = false;
            record.CheckedOutToId = null;
            record.CheckedOutTo = null;

            await _context.SaveChangesAsync();

            // Notify the user the record was checked out to.
            var holder = await _userManager.FindByIdAsync(holderId);

            await NotifyAsync(
                holder?.Email,
                $"Record {record.BarCode} has been checked in",
                $@"
                <p>The record <strong>{WebUtility.HtmlEncode(record.BarCode)}</strong>
                that you had checked out has been returned
                and is now checked in.</p>
                <p>Returned: {now:f} UTC</p>");

            return RecordTransitionResult.Success(
                "Record successfully checked in.",
                RecordState.Available);
        }

        // AVAILABLE / CHECKED OUT -> CHECKED OUT (to a different user)
        // Admin-only. Used by the bulk "Checked Out To" update so that it follows the same rules as everything else.
        public async Task<RecordTransitionResult> ReassignAsync(
            Guid id, string newUserId, string adminUserId)
        {
            var record = await FindRecordAsync(id);

            if (record == null)
                return RecordTransitionResult.Failure("Record not found.");

            var state = GetState(record);

            if (!await IsAdminAsync(adminUserId))
                return RecordTransitionResult.Failure(
                    "Only an admin can reassign a record.", state);

            if (state == RecordState.Invalid)
                return RecordTransitionResult.Failure(
                    InvalidStateMessage, state);

            if (state != RecordState.Available &&
                state != RecordState.CheckedOut)
                return RecordTransitionResult.Failure(
                    "Record has an open request. The request must be canceled before the record can be assigned to someone else.",
                    state);

            if (record.Expunged)
                return RecordTransitionResult.Failure(
                    "Record has been expunged and cannot be checked out.",
                    state);

            var newUser = string.IsNullOrEmpty(newUserId)
                ? null
                : await _userManager.FindByIdAsync(newUserId);

            if (newUser == null)
                return RecordTransitionResult.Failure(
                    "User could not be found.", state);

            if (state == RecordState.CheckedOut &&
                record.CheckedOutToId == newUser.Id)
                return RecordTransitionResult.Success(
                    "Record is already checked out to this user.", state);

            var formerHolder = record.CheckedOutToId != null
                ? await _userManager.FindByIdAsync(record.CheckedOutToId)
                : null;

            var now = DateTime.UtcNow;

            // Check the record in from whoever holds it now.
            await CloseOpenCheckoutsAsync(id, now);

            record.Requested = false;
            record.ReadyForPickup = false;
            record.CheckedOut = true;
            record.CheckedOutToId = newUser.Id;
            record.CheckedOutTo = newUser;

            _context.CheckoutHistory.Add(new CheckoutHistory
            {
                RecordItemId = record.ID,
                UserId = newUser.Id,
                CheckedOutDate = now,
                ReturnedDate = null
            });

            await _context.SaveChangesAsync();

            var recordLabel =
                $"barcode <strong>{WebUtility.HtmlEncode(record.BarCode)}</strong> (case {WebUtility.HtmlEncode(record.CIS)})";

            await NotifyAsync(
                formerHolder?.Email,
                "A record has been checked in from you",
                $"<p>The record with {recordLabel} that was checked out to you has been checked in and reassigned to another user.</p>");

            await NotifyAsync(
                newUser.Email,
                "A record has been checked out to you",
                $"<p>The record with {recordLabel} has been checked out to you.</p>");

            return RecordTransitionResult.Success(
                "Record reassigned.", RecordState.CheckedOut);
        }

        // INVALID -> AVAILABLE
        // Admin-only. The one way out for a record whose flags do not add up to a real state.
        public async Task<RecordTransitionResult> ResetToAvailableAsync(
            Guid id, string adminUserId)
        {
            var record = await FindRecordAsync(id);

            if (record == null)
                return RecordTransitionResult.Failure("Record not found.");

            var state = GetState(record);

            var admin = await FindAdminAsync(adminUserId);

            if (admin == null)
                return RecordTransitionResult.Failure(
                    "Only an admin can reset a record.", state);

            if (state != RecordState.Invalid)
                return RecordTransitionResult.Failure(
                    "Record is in a valid state and does not need to be reset.",
                    state);

            var now = DateTime.UtcNow;

            await CloseOpenCheckoutsAsync(id, now);

            // Audit row (not an open checkout) describing what the record looked like before the reset.
            _context.CheckoutHistory.Add(new CheckoutHistory
            {
                RecordItemId = record.ID,
                UserId = admin.Id,
                CheckedOutDate = now,
                ReturnedDate = now,
                DeliveryMessage =
                    $"State reset to Available by {admin.Email} on {now:yyyy-MM-dd}. " +
                    $"Was: CheckedOut={record.CheckedOut}, Requested={record.Requested}, " +
                    $"ReadyForPickup={record.ReadyForPickup}, " +
                    $"user={record.CheckedOutTo?.Email ?? "(none)"}."
            });

            record.CheckedOut = false;
            record.Requested = false;
            record.ReadyForPickup = false;
            record.CheckedOutToId = null;
            record.CheckedOutTo = null;

            await _context.SaveChangesAsync();

            return RecordTransitionResult.Success(
                "Record reset to available.", RecordState.Available);
        }
    }
}
