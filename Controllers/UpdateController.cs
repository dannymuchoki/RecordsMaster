using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;
using CsvHelper;
using RecordsMaster.Services;
using CsvHelper.Configuration;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using RecordsMaster.Models;
using RecordsMaster.Data;
using System;

namespace RecordsMaster.Controllers
{
    [Authorize(Roles = "Admin")]
    public class UpdateController : Controller
    {
        private readonly AppDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IEmailSender _emailSender;
        private readonly IRecordStateService _recordStateService;

        public UpdateController(AppDbContext context, UserManager<ApplicationUser> userManager, IEmailSender emailSender, IRecordStateService recordStateService)
        {
            _context = context;
            _userManager = userManager;
            _emailSender = emailSender;
            _recordStateService = recordStateService;
        }

        public IActionResult Update()
        {
            return View();
        }

        // Fields that may be bulk-updated. Key = value posted by the form/third CSV column target,
        // Value = friendly name used in status messages.
        private static readonly Dictionary<string, string> UpdatableFields = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Location"] = "Location",
            ["BoxNumber"] = "Box Number",
            ["Digitized"] = "Digitized",
            ["ClosingDate"] = "Closing Date",
            ["DestroyDate"] = "Destroy Date",
            ["Expunged"] = "Expunged",
            ["CheckedOutTo"] = "Checked Out To",
        };

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Update(IFormFile file, string updateField)
        {
            if (file == null || file.Length == 0)
            {
                TempData["Error"] = "Please upload a valid CSV file.";
                return RedirectToAction("Update");
            }

            if (string.IsNullOrWhiteSpace(updateField) || !UpdatableFields.ContainsKey(updateField))
            {
                TempData["Error"] = "Please choose a valid field to update.";
                return RedirectToAction("Update");
            }

            var errorMessages = new List<string>();
            var newUsers = new List<ApplicationUser>();
            var currentUserId = _userManager.GetUserId(User); // the admin performing the update, recorded on each audit entry
            int updatedCount = 0;
            int rowNumber = 2; // Assuming header is row 1

            try
            {
                using (var stream = new StreamReader(file.OpenReadStream()))
                {
                    var csvConfig = new CsvConfiguration(CultureInfo.InvariantCulture)
                    {
                        HasHeaderRecord = true,
                        HeaderValidated = null,
                        MissingFieldFound = null
                    };

                    using (var csv = new CsvReader(stream, csvConfig))
                    {
                        csv.Read();
                        csv.ReadHeader();

                        while (csv.Read())
                        {
                            // Column layout: 0 = CIS/case number, 1 = barcode, 2 = new value for the chosen field.
                            var barcode = csv.GetField(1)?.Trim();
                            var rawValue = csv.GetField(2)?.Trim();

                            if (string.IsNullOrWhiteSpace(barcode))
                            {
                                errorMessages.Add($"Row {rowNumber}: barcode is required.");
                                rowNumber++;
                                continue;
                            }

                            // Records are matched by barcode alone.
                            var record = _context.RecordItems.FirstOrDefault(r => r.BarCode == barcode);
                            if (record == null)
                            {
                                errorMessages.Add($"Row {rowNumber}: No record found with barcode '{barcode}'.");
                                rowNumber++;
                                continue;
                            }

                            // CheckedOutTo needs async user lookup/creation and goes through the state machine, so it's handled separately.
                            var (applyError, changeMessage) = updateField.Equals("CheckedOutTo", StringComparison.OrdinalIgnoreCase)
                                ? await ApplyCheckedOutToUpdate(record, rawValue, newUsers, currentUserId)
                                : ApplyFieldUpdate(record, updateField, rawValue);
                            if (applyError != null)
                            {
                                errorMessages.Add($"Row {rowNumber}: {applyError}");
                                rowNumber++;
                                continue;
                            }

                            // Log each actual change as a history entry describing the former and new value.
                            // These are audit rows, not open checkouts, so CheckedOutDate and ReturnedDate match. The open checkout row for a reassignment is written by RecordStateService.ReassignAsync.
                            if (changeMessage != null)
                            {
                                var loggedAt = DateTime.UtcNow;
                                _context.CheckoutHistory.Add(new CheckoutHistory
                                {
                                    RecordItemId = record.ID,
                                    UserId = currentUserId!,
                                    CheckedOutDate = loggedAt,
                                    ReturnedDate = loggedAt,
                                    DeliveryMessage = changeMessage
                                });
                                updatedCount++;
                            }
                            rowNumber++;
                        }
                    }
                }

                // Save all valid records regardless of errors
                await _context.SaveChangesAsync();

                // Send each newly created user a password reset link so they can set their password
                foreach (var newUser in newUsers)
                {
                    var token = await _userManager.GeneratePasswordResetTokenAsync(newUser);
                    var resetLink = Url.Action(
                        "ConfirmPasswordReset",
                        "PasswordReset",
                        new { userId = newUser.Id, token },
                        protocol: Request.Scheme
                    );
                    var subject = "You have been added to RecordsMaster";
                    var message = $@"
                        <p>An account has been created for you in RecordsMaster.</p>
                        <p>Click the link below to set your password. This link can only be used once:</p>
                        <p><a href='{resetLink}'>Set Password</a></p>";
                    try
                    {
                        await _emailSender.SendEmailAsync(newUser.Email!, subject, message);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Failed to send welcome email to {newUser.Email}: {ex.Message}");
                    }
                }

                if (errorMessages.Any())
                {
                    TempData["Warning"] = $"{updatedCount} record(s) updated. {errorMessages.Count} row(s) had errors.";
                    TempData["Errors"] = string.Join("|", errorMessages);
                    return RedirectToAction("Update");
                }

                TempData["Success"] = $"{updatedCount} record(s) updated successfully ({UpdatableFields[updateField]}).";
                return RedirectToAction("Update");
            }
            catch (Exception ex)
            {
                TempData["Error"] = $"An error occurred while processing the file: {ex.Message}";
                return RedirectToAction("Update");
            }
        }

        // Parses rawValue for the chosen field and applies it to the record.
        // Returns (error, changeMessage): error is non-null on a parse failure; changeMessage describes an
        // actual change and is null when the value was blank/unchanged (so nothing is logged or counted).
        private static (string? error, string? changeMessage) ApplyFieldUpdate(RecordItemModel record, string field, string? rawValue)
        {
            // For the nullable fields below, a blank value means "leave unchanged" rather than clearing.
            switch (field)
            {
                case "Location":
                    if (string.IsNullOrWhiteSpace(rawValue) || rawValue == record.Location) return (null, null);
                    var locMsg = $"Location changed from '{record.Location ?? "(none)"}' to '{rawValue}'.";
                    record.Location = rawValue;
                    return (null, locMsg);

                case "BoxNumber":
                    if (string.IsNullOrWhiteSpace(rawValue)) return (null, null);
                    if (!int.TryParse(rawValue, out var box) || box < 1)
                        return ($"'{rawValue}' is not a valid positive box number.", null);
                    if (box == record.BoxNumber) return (null, null);
                    var boxMsg = $"Box Number changed from '{record.BoxNumber?.ToString() ?? "(none)"}' to '{box}'.";
                    record.BoxNumber = box;
                    return (null, boxMsg);

                case "ClosingDate":
                    if (string.IsNullOrWhiteSpace(rawValue)) return (null, null);
                    if (!DateTime.TryParse(rawValue, CultureInfo.InvariantCulture, DateTimeStyles.None, out var closing))
                        return ($"'{rawValue}' is not a valid date.", null);
                    if (closing == record.ClosingDate) return (null, null);
                    var closingMsg = $"Closing Date changed from '{record.ClosingDate?.ToString("yyyy-MM-dd") ?? "(none)"}' to '{closing:yyyy-MM-dd}'.";
                    record.ClosingDate = closing;
                    return (null, closingMsg);

                case "DestroyDate":
                    if (string.IsNullOrWhiteSpace(rawValue)) return (null, null);
                    if (!DateTime.TryParse(rawValue, CultureInfo.InvariantCulture, DateTimeStyles.None, out var destroy))
                        return ($"'{rawValue}' is not a valid date.", null);
                    if (destroy == record.DestroyDate) return (null, null);
                    var destroyMsg = $"Destroy Date changed from '{record.DestroyDate?.ToString("yyyy-MM-dd") ?? "(none)"}' to '{destroy:yyyy-MM-dd}'.";
                    record.DestroyDate = destroy;
                    return (null, destroyMsg);

                // For the boolean fields, a blank value is treated as false.
                case "Digitized":
                    bool digitized = false;
                    if (!string.IsNullOrWhiteSpace(rawValue) && !TryParseBool(rawValue, out digitized))
                        return ($"'{rawValue}' is not a valid true/false value.", null);
                    if (digitized == record.Digitized) return (null, null);
                    var digMsg = $"Digitized changed from '{record.Digitized}' to '{digitized}'.";
                    record.Digitized = digitized;
                    record.ReturnedFromDigitization = true;
                    return (null, digMsg);

                case "Expunged":
                    bool expunged = false;
                    if (!string.IsNullOrWhiteSpace(rawValue) && !TryParseBool(rawValue, out expunged))
                        return ($"'{rawValue}' is not a valid true/false value.", null);
                    if (expunged == record.Expunged) return (null, null);
                    // A record that somebody has requested (including ready for pickup) or checked out cannot be expunged.
                    // Cancel the request or check the record in first.
                    if (expunged && record.CheckedOut)
                        return ("Record is checked out and cannot be marked as expunged. Check it in first.", null);
                    if (expunged && (record.Requested || record.ReadyForPickup))
                        return ("Record has been requested and cannot be marked as expunged. The request must be canceled first.", null);
                    var expMsg = $"Expunged changed from '{record.Expunged}' to '{expunged}'.";
                    record.Expunged = expunged;
                    return (null, expMsg);

                default:
                    return ("Unknown field.", null);
            }
        }

        // Reassigns a record's checkout to the user identified by the email in rawValue, creating the user if needed.
        // The reassignment itself goes through IRecordStateService.ReassignAsync, which enforces the state rules
        // (not expunged, no open request, valid state), closes the former holder's checkouts, saves, and emails
        // both the former and new holders. A blank value leaves the checkout unchanged.
        // Returns (error, changeMessage); changeMessage is null when nothing changed.
        private async Task<(string? error, string? changeMessage)> ApplyCheckedOutToUpdate(
            RecordItemModel record, string? rawValue, List<ApplicationUser> newUsers, string? adminUserId)
        {
            if (string.IsNullOrWhiteSpace(rawValue)) return (null, null);
            if (!rawValue.Contains('@'))
                return ($"'{rawValue}' is not a valid email address.", null);

            var newUser = await _userManager.FindByEmailAsync(rawValue);
            if (newUser == null)
            {
                newUser = new ApplicationUser
                {
                    UserName = rawValue,
                    Email = rawValue,
                };
                var createResult = await _userManager.CreateAsync(newUser);
                if (!createResult.Succeeded)
                    return ($"Could not create user '{rawValue}': {string.Join("; ", createResult.Errors.Select(e => e.Description))}", null);
                await _userManager.AddToRoleAsync(newUser, "User");
                newUsers.Add(newUser);
            }

            // Already checked out to this user: nothing to change.
            if (record.CheckedOutToId == newUser.Id && record.CheckedOut)
                return (null, null);

            // Capture the current holder before the service changes it, for the audit message.
            var formerAssignee = "(none)";
            if (!string.IsNullOrEmpty(record.CheckedOutToId))
            {
                var formerUser = await _userManager.FindByIdAsync(record.CheckedOutToId);
                formerAssignee = formerUser?.Email ?? record.CheckedOutToId;
            }

            var result = await _recordStateService.ReassignAsync(record.ID, newUser.Id, adminUserId ?? string.Empty);
            if (!result.Succeeded)
                return (result.Message, null);

            return (null, $"Checked Out To changed from '{formerAssignee}' to '{newUser.Email}'.");
        }

        // Accepts true/false plus common yes/no and 1/0 spellings.
        private static bool TryParseBool(string? value, out bool result)
        {
            result = false;
            if (string.IsNullOrWhiteSpace(value)) return false;
            switch (value.Trim().ToLowerInvariant())
            {
                case "true": case "yes": case "y": case "1": result = true; return true;
                case "false": case "no": case "n": case "0": result = false; return true;
                default: return bool.TryParse(value, out result);
            }
        }
    }
}