using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RecordsMaster.Models; // For ApplicationUser
using RecordsMaster.Services;

namespace RecordsMaster.Controllers
{
    // This controller handles user account management, including login, registration, and user roles. The views are in the Views/Account folder. This is written pretty broadly - there are many security changes you can make depending on your situation. ƒ
    public class AccountController : Controller
    {
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IConfiguration _config;
        private readonly IEmailSender _emailSender;
        private readonly ILogger<AccountController> _logger;
        private readonly Regex _emailFormatRegex;
        private readonly string _emailPattern;
        private readonly bool _enforceEmailFormat;
        private readonly string _emailExample;

        public AccountController(UserManager<ApplicationUser> userManager, SignInManager<ApplicationUser> signInManager, IEmailSender emailSender, IConfiguration config, ILogger<AccountController> logger)
        {
            _userManager = userManager;
            _signInManager = signInManager;
            _emailSender = emailSender;
            _config = config;
            _logger = logger;
            _emailPattern = config["AccountSignupRegex"] ?? @"^[A-Za-z][A-Za-z0-9\-]*\.[A-Za-z][A-Za-z0-9\-]*@domain\.tld";
            _emailFormatRegex = new Regex(
                $"^(?:{_emailPattern})$",
                RegexOptions.Compiled | RegexOptions.IgnoreCase);
            // If this is true, the email signup regex is enforced in Register
            _enforceEmailFormat = config.GetValue<bool>("EnforceAccountSignupRegex");
            // A human-readable example of an email that satisfies AccountSignupRegex. (Keep this next to the regex in appsettings.json and change the two together.)
            _emailExample = config["AccountSignupExample"] ?? "firstname.lastname@domain.tld";
        }

        // The Register view needs these every time it renders, including after a failed post.
        private void SetRegisterViewData()
        {
            ViewBag.EmailPattern = _emailPattern;
            ViewBag.EnforceAccountRegexValue = _enforceEmailFormat;
            ViewBag.EmailExample = _emailExample;
        }
        // This action returns a view that lists all users and their roles.
        // It uses a tuple to pair each user with a boolean indicating if they are in the "User" role.
        // The view will display the user email and whether they are a regular user or not.
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> UserRoles()
        {
            var users = _userManager.Users.ToList();
            var adminEmail = _config["Notification:AdminEmail"];
            ViewBag.AdminEmail = adminEmail; // used in the UserRoles.cshtml view.
            var model = new List<(ApplicationUser User, bool IsUserRole, bool IsAdminRole, bool IsCourtRequestorRole)>();
            foreach (var user in users)
            {
                var roles = await _userManager.GetRolesAsync(user);
                model.Add((user, roles.Contains("User"), roles.Contains("Admin"), roles.Contains("Court Requestors")));
            }
            return View(model);
        }


        [Authorize(Roles = "Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetUserRole(string userId, string role)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user != null)

            {
                // Cannot modify superuser.
                var adminEmail = _config["Notification:AdminEmail"];
                if (user.Email == adminEmail)
                {
                    return RedirectToAction(nameof(UserRoles));
                }

                var currentRoles = await _userManager.GetRolesAsync(user);

                // The app's roles are mutually exclusive: a user holds exactly one of these, or None.
                var managedRoles = new[] { "Admin", "User", "Court Requestors" };

                // Drop any managed role the user currently holds, except the one being assigned.
                var rolesToRemove = currentRoles.Intersect(managedRoles).Where(r => r != role).ToList();
                if (rolesToRemove.Count > 0)
                {
                    await _userManager.RemoveFromRolesAsync(user, rolesToRemove);
                }

                // "None" just clears roles; otherwise add the requested role if valid and not already held.
                if (role != "None" && managedRoles.Contains(role) && !currentRoles.Contains(role))
                {
                    await _userManager.AddToRoleAsync(user, role);
                }
            }
            return RedirectToAction(nameof(UserRoles));
        }

        public IActionResult Login() => View();

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(string email, string password)
        {
            var result = await _signInManager.PasswordSignInAsync(email, password, false, false);
            if (result.Succeeded)
            {
                return RedirectToAction("Index", "Home");
            }
            ModelState.AddModelError("", "Invalid login attempt");


            return View();
        }

        public IActionResult Register()
        {
            /* Pass the email regex to the view */
            SetRegisterViewData();
            return View();
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Register(string email, string password)
        {
            SetRegisterViewData();

            //Check EnforceAccountSignupRegex in appsettings to toggle this.
            if (_enforceEmailFormat)
            {
                if (string.IsNullOrWhiteSpace(email) || !_emailFormatRegex.IsMatch(email))
                {
                    ModelState.AddModelError("", $"Email must be in the format {_emailExample}");
                    return View();
                }

            }

            // Create a new ApplicationUser.
            var user = new ApplicationUser { UserName = email, Email = email };
            var result = await _userManager.CreateAsync(user, password);
            if (result.Succeeded)
            {
                await _signInManager.SignInAsync(user, isPersistent: false);

                var subject = $@"New Account - {email}";
                var message = $@"
                    New user  {email} has signed up. You will need to enable their access.</p>
                    <p><strong>Time (UTC):</strong> {DateTime.UtcNow}</p>";

                var adminEmail = _config["Notification:NotificationMailbox"];
                var emailSender = _emailSender;
                var logger = _logger;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await emailSender.SendEmailAsync(adminEmail!, subject, message);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Failed to send user sign up email confirmation to mailbox");
                    }
                });

                return RedirectToAction("Index", "Home");
            }
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError("", error.Description);
            }
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await _signInManager.SignOutAsync();
            return RedirectToAction("Index", "Home");
        }
    }
}