// The long-awaited RecordsMaster state machine
using System;
using System.Linq;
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

        Task<RecordTransitionResult> CancelRequestAsync(Guid id);

        Task<RecordTransitionResult> ReadyForPickupAsync(Guid id);

        Task<RecordTransitionResult> CheckoutAsync(
            Guid id, string userId,
            string deliveryOption, string? deliveryMessage);

        Task<RecordTransitionResult> CheckInAsync(Guid id);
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

        // Determine current state
        public static RecordState GetState(RecordItemModel record)
        {
            if (record.CheckedOut &&
                !record.Requested &&
                !record.ReadyForPickup)
                return RecordState.CheckedOut;

            if (!record.CheckedOut &&
                record.Requested &&
                record.ReadyForPickup)
                return RecordState.ReadyForPickup;

            if (!record.CheckedOut &&
                record.Requested &&
                !record.ReadyForPickup)
                return RecordState.Requested;

            if (!record.CheckedOut &&
                !record.Requested &&
                !record.ReadyForPickup)
                return RecordState.Available;

            return RecordState.Invalid;
        }

        private Task<RecordItemModel?> FindRecordAsync(Guid id)
        {
            return _context.RecordItems
                .Include(r => r.CheckedOutTo)
                .FirstOrDefaultAsync(r => r.ID == id);
        }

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
                <p><strong>Record:</strong> {record.BarCode}</p>
                <p><strong>Requested by:</strong> {user.Email}</p>
                <p><strong>Time (UTC):</strong> {DateTime.UtcNow}</p>
                <p>Check the RecordsMaster dashboard.</p>");

            return RecordTransitionResult.Success(
                "Record requested.", RecordState.Requested);
        }

        // REQUESTED / READY -> AVAILABLE
        public async Task<RecordTransitionResult> CancelRequestAsync(Guid id)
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

            var user = record.CheckedOutToId != null
                ? await _userManager.FindByIdAsync(record.CheckedOutToId)
                : null;

            var today = DateTime.UtcNow;

            if (user != null)
            {
                _context.CheckoutHistory.Add(new CheckoutHistory
                {
                    RecordItemId = record.ID,
                    UserId = user.Id,
                    CheckedOutDate = today,
                    ReturnedDate = today,
                    DeliveryMessage =
                        $"Canceled by {user.Email} on {today:yyyy-MM-dd}"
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
                <p><strong>Record:</strong> {record.BarCode}</p>
                <p><strong>Requested by:</strong> {user?.Email}</p>
                <p><strong>Time (UTC):</strong> {today}</p>
                <p>This request has been removed from the RecordsMaster dashboard.
                Please re-shelve it.</p>");

            return RecordTransitionResult.Success(
                "Request canceled.", RecordState.Available);
        }

        // REQUESTED -> READY FOR PICKUP
        public async Task<RecordTransitionResult> ReadyForPickupAsync(Guid id)
        {
            var record = await FindRecordAsync(id);

            if (record == null)
                return RecordTransitionResult.Failure("Record not found.");

            var state = GetState(record);

            if (state != RecordState.Requested)
                return RecordTransitionResult.Failure(
                    "Record must have an active request before it can be marked ready.",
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
                <p><strong>Record:</strong> {record.BarCode}</p>
                <p><strong>Requested by:</strong> {user.Email}</p>
                <p><strong>Time (UTC):</strong> {DateTime.UtcNow}</p>
                <p>Go to RecordsMaster to check out your record.</p>");

            return RecordTransitionResult.Success(
                "Record is ready for pickup.",
                RecordState.ReadyForPickup);
        }

        // AVAILABLE / REQUESTED / READY -> CHECKED OUT
        public async Task<RecordTransitionResult> CheckoutAsync(
            Guid id,
            string userId,
            string deliveryOption,
            string? deliveryMessage)
        {
            if (string.IsNullOrWhiteSpace(deliveryOption))
                return RecordTransitionResult.Failure(
                    "Please select a delivery option.");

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
                    "Record has an invalid state.", state);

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
                $"<p><strong>Delivery:</strong> {resolvedMessage}</p>";

            var subject =
                $"Record {record.BarCode} checked out by {user.Email}";

            await NotifyAsync(
                AdminEmail,
                subject,
                $@"
                <p><strong>Record:</strong> {record.BarCode}</p>
                <p><strong>Checked Out By:</strong> {user.Email}</p>
                <p><strong>Time (UTC):</strong> {now}</p>
                {deliveryInfo}");

            await NotifyAsync(
                user.Email,
                subject,
                $@"
                <h1>Bring this with you</h1>
                <h2>This is your receipt</h2>
                <p><strong>Record:</strong> {record.BarCode}</p>
                <p><strong>Checked Out By:</strong> {user.Email}</p>
                <p><strong>Time (UTC):</strong> {now}</p>
                {deliveryInfo}");

            return RecordTransitionResult.Success(
                "Record successfully checked out. Bring this page to receive the record.",
                RecordState.CheckedOut);
        }

        // CHECKED OUT -> AVAILABLE
        public async Task<RecordTransitionResult> CheckInAsync(Guid id)
        {
            var record = await FindRecordAsync(id);

            if (record == null)
                return RecordTransitionResult.Failure("Record not found.");

            var state = GetState(record);

            if (state != RecordState.CheckedOut)
                return RecordTransitionResult.Failure(
                    "Record is already checked in.", state);

            var now = DateTime.UtcNow;

            var history = await _context.CheckoutHistory
                .Where(ch =>
                    ch.RecordItemId == id &&
                    ch.ReturnedDate == null)
                .OrderByDescending(ch => ch.CheckedOutDate)
                .FirstOrDefaultAsync();

            if (history != null)
                history.ReturnedDate = now;

            record.CheckedOut = false;
            record.Requested = false;
            record.ReadyForPickup = false;
            record.CheckedOutToId = null;
            record.CheckedOutTo = null;

            await _context.SaveChangesAsync();

            if (history != null)
            {
                var user = await _userManager.FindByIdAsync(history.UserId);

                if (!string.IsNullOrWhiteSpace(user?.Email))
                {
                    await NotifyAsync(
                        user.Email,
                        $"Record {record.BarCode} has been checked in",
                        $@"
                        <p>The record <strong>{record.BarCode}</strong>
                        that you had checked out has been returned
                        and is now checked in.</p>
                        <p>Returned: {now:f} UTC</p>");
                }
            }

            return RecordTransitionResult.Success(
                "Record successfully checked in.",
                RecordState.Available);
        }
    }
}
