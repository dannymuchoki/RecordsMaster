# RecordsMaster

**RecordsMaster** is a simple inventory management application. I made RecordsMaster for the records management program I led at [Montgomery County's Department of Health and Human Services](https://www.montgomerycountymd.gov/department-health-human-services). 

Making RecordsMaster was partially a learning experience for me (I had no previous experience with .NET). Still! The best way to learn anything is to jump right in. At completion, RecordsMaster [saved Montgomery County over $100,000 in development costs](https://www.mocomonitor.com/items/dhhs-staff-build-internal-records-app-saves-county-100k-3877). 

![DHHS Staff Build Internal Records App, Saves County $100K](wwwroot/files/moco-monitor.png)

I left Montgomery County government in June 2026, so I'm no longer actively developing/maintaining RecordsMaster for its original use-case. I will make periodic updates as time and resources permit. For the most part, this project is archived. I'll leave it here as a civic coding example.  

### December 2026 updates: 
- The record request lifecycle  now runs through the `RecordStateService` state machine. 
- I added a GNU GPL license for this state machine version of RecordsMaster. 
- Removed .NET 9 support after EOL, and made some minor security updates. 
- I've tried to keep RecordsMaster relatively light on dependencies. Use `dotnet list package --vulnerable --include-transitive` to identify packages with security risks. 

> But wait, Danny. Aren't you a lawyer by training? 

Yes I am. But I also used to make things for the web before I was a lawyer. So this was a perfect synergy of skillsets. RecordsMaster uses repeatable software patterns that should make it easy to pick up and modify, namely:

- Model, view, controller (MVC) for the overall structure.
- Factories for database contexts. 
- A state machine for the records lifecycle. 

I made RecordsMaster for three reasons:
1. I could not find anything on the market that met the records management program's needs at a reasonable cost.
2. C# and .NET were known to the IT team at Montgomery County, so this is something they could build upon.  
3. I could make the code public so that others who have similar challenges can reuse it for their purposes. 

I optimized RecordsMaster for organizations that use Microsoft IIS servers, which is usually public service organizations. This is a regular .NET app; it should be possible to make this into a docker file or deploy it to the cloud. 

If you have questions or feedback, you can reach me via my [website](https://dannymuchoki.com).

# Overall setup steps:
1. Rename appsettings-prod.json to appsettings.json. Replace the placeholder email address values, and modify the account signup regular expression. 
2. (Optional) create a `file.csv` using the `original_data_template.csv` for the data you want to migrate at initial setup.
3. (Optional) use a backup checkout history by renaming it `checkout_history_backup.csv` at initial setup. 
4. Choose a development environment (Development or Production).
4. Run the migrations.
5. Build the application.
6. Run the application. 

# Before anything, rename 'appsettings-prod.json' to 'appsettings.json'
0. Rename 'appsettings-prod.json' to 'appsettings.json' - this is a template appsettings file. The app won't run without this step. This step exists to make sure the user reads the instructions 🙂
1. Modify the default admin and user email addresses in the `UserSeedData` key in appsettings.
2. Add the email boxes you'd like to use in appsettings for notifications or test users. 
3. The default admin user in appsettings under the `AdminEmail` key is referenced in the UserRoles.cshtml view. This is done to avoid accidentally self-nerfing the admin user. This user will see "this user's permissions cannot be modified".
4. You will need to enter an SMTP server in appsettings for email to work. SMTP uses MailKit.
5. You can specify users to exclude in the `ExcludedUsers` list. Why is this useful? If people leave the organization, you can remove their permissions in the Manage Users view. If you put them in the `ExcludedUsers` list, they won't show up in the Manage Users view at all. It just keeps the view neat. 
6. The `AccountSignupRegex` enforces a `firstname.lastname@example.com` rule for user signups. You can disable this entirely in appsettings using the `EnforceAccountSignupRegex` key. For a crash course on regex (i.e. regular expressions) [check out the Wikipedia article](https://en.wikipedia.org/wiki/Regular_expression) and experiment on [regex101](https://regex101.com/).  

## Appsettings holds most of the configurations you need to change.
You can use it to set up the admin users, mailboxes, how many pages the List view should have, and the (I highly discourage this!) database credentials.

.NET supports having a Production appsettings (appsettings.Production.json) and a Development appsettings (appsettings.Development.json). I didn't do that here because the only environmental difference in RecordsMaster is the database.

# Rename 'original_data_template.csv' to 'file.csv' if you want to populate the table at initial migration.
RecordsMaster will populate your database at first run with whatever data you put in file.csv. If you include which user's email address has a record checked out at initial migration, RecordsMaster will create a user and associate the record with them.

This user will need to reset their password to get access to their account. See the `original_data_template.csv` file's 'CheckedOutTo' column.

Otherwise, the seeded data in Program.cs will populate the table. You can use the upload template to add more record items.

Data uploads are limited to the Admin users, so RecordsMaster doesn't do a lot of sanitization for you. It's up to you to make sure your data is clean (or implement other safeguards).

# Checkout History Note
The superuser can download checkout history along with the entire database contents in a .zip file from the 'List' view. The button says 'Download All'.

You can use the two .csv files in the .zip archive to re-populate the database, users, and checkout history. Name the records database .csv as `file.csv` and the record checkout .csv to `checkout_history_backup.csv`. This will populate the database at initial setup. 

This feature was useful in development and survives as a last-resort restore method. If you back up your database regularly, you should never need to use this.

# Set the development environment to Production or Development
0. You can do this in `launchsettings.json` (for local development), or in the web.config (for production servers).

# In Development mode:
Migrations will create the SQLite database with the admin user, a test user, and the seeded information.

Migrations in Development (use `--context SqliteAppDbContext`)

`dotnet ef migrations add MyChange --context SqliteAppDbContext`

You need the `--context` flag because .NET doesn't read environment variables when checking the database context (i.e. it needs you to explicitly say which database to use). The SQLite and SQL contexts each have context factory classes in the 'Data' directory that run at design time. This solves a type issue that kept coming up when I just had two different AppDbContexts.

.NET **does** read environment variables when loading or running the app in Program.cs though.

In Development, the migrations will be in a subdirectory of 'Migrations' called 'SQLite' or 'SQLite Migrations'.

If in Development, make sure to uncomment this section of RecordsMaster.csproj.

```xml
<Content Include="testdb.db">
    <CopyToPublishDirectory>Always</CopyToPublishDirectory>
</Content>
```

This will ensure the Development SQLite database (`testdb.db`) is included in your published directory. Remove this in Production because your database will be remote.

# In Production mode:
The database will be SQL, and the migrations will run using your database credentials. Ensure you have the ability to run migrations. Follow your administrator's rules on securing database credentials. I recommend against keeping them in appsettings generally.

# SQL Server (production)
`dotnet ef migrations add MyChange --context AppDbContext`

The migrations will be in the root 'Migrations' directory.

# When running for the first time, do these things
0. `dotnet ef migrations add InitialMigration --context AppDbContext` (or `SqliteAppDbContext`)
1. `dotnet ef database update --context AppDbContext` (or `SqliteAppDbContext`)
2. `dotnet ef migrations add AddIdentityRoleSupport --context AppDbContext` (or `SqliteAppDbContext`)
3. `dotnet ef database update --context AppDbContext` (or `SqliteAppDbContext`)
4. `dotnet build`
5. `dotnet watch run` (tracks live changes)

Consider creating shell scripts and naming them very differently. `DevelopmentSetup.txt` has examples you can use.

# To run

`dotnet watch run --project RecordsMaster.csproj`

# To publish and deploy:

`dotnet publish -c Release -o ./publish`

This will put the binaries in a /publish directory right in the root directory. If you are mapped to a remote server, you can publish to that remote server.

# App overall
The app runs on three models and the default ApplicationUser.
1. `RecordItemsModel` tied to the default ApplicationUser.
2. `CheckOutHistory`, which tracks when a record was checked in and out as well as cancellations. 
3. The default `ApplicationUser` (so you don't need to create a model for the users).

There is a `PreBarCodeRecordModel` but it's not in use.

## Concurrency Warning
This app doesn't handle concurrency because the userbase was small, and the chances of collision minimal. If you need concurrency support, EF core supports [handing concurrency conflicts](https://learn.microsoft.com/en-us/ef/core/saving/concurrency?tabs=data-annotations). I leave this as an exercise for the reader. 

## Users
The "superuser" is defined in AppSettings under the `AdminEmail` key. Whoever has access to the `AdminEmail` email address shall be the superuser.

The superuser is the only one who can create new admin users. The superuser cannot modify their own permissions.

Admin users can:
1. Update records.
2. Upload new records.
3. Grant and revoke access to regular users.

Regular users can request and check out record items.

## Controllers
The app has eight controllers. The controllers, as the name suggests, control what the user sees in the views. Each controller has a corresponding view in the 'Views' directory. Each controller has different methods (or things that you can do with the data in the database).

Admin users can see what each user has requested or checked out via the 'Manage Users' page. Click on the username hyperlink to access the user's record view. There is also a method that will wipe the database, but you must manually configure it. It is only useful in testing and activating it is left as an exercise for the reader (i.e. me when I forget how to call methods in .NET).

### AccountController
This controller manages accounts, registration, and permissions. Only the superuser can create new admins.

#### Overall:

```
                ┌─────────────────────┐
                │   ASP.NET Identity  │
                │ UserManager         │
                │ SignInManager       │
                └─────────┬───────────┘
                          │
                          ↓
        ┌────────────────────────────────┐
        │     AccountController          │
        │                                │
        │ Login / Register / Logout      │
        │ Role Management (Admin only)   │
        └─────────┬──────────────────────┘
                  │
     ┌────────────┼─────────────┐
     ↓            ↓             ↓
 Login        Register       Admin Roles
 Flow         Flow           Flow
```

#### Login
This view logs users in. 

```
User → /Account/Login (GET)
          ↓
   Login Page Rendered
          ↓
User submits email + password
          ↓
/Account/Login (POST)
          ↓
SignInManager.PasswordSignInAsync(email, password)
          ↓
   ┌───────────────┐
   │ Success?       │
   └──────┬────────┘
          │Yes
          ↓
 Redirect → Home/Index

          │No
          ↓
 ModelState error ("Invalid login attempt")
          ↓
 Return Login View
```

#### Registration
This view registers users. 

```
 User → /Account/Register (GET)
          ↓
   Register Page Rendered
          ↓
User submits email + password
          ↓
/Account/Register (POST)
          ↓
Email format validation (Regex) - can be disabled in the view and controller
          ↓
   ┌───────────────┐
   │ Valid email?   │
   └──────┬────────┘
          │No
          ↓
 Return Register View + error

          │Yes
          ↓
UserManager.CreateAsync(user, password)
          ↓
   ┌───────────────┐
   │ Create success?│
   └──────┬────────┘
          │No
          ↓
 Return View + Identity errors

          │Yes
          ↓
SignInManager.SignInAsync(user)
          ↓
Fire-and-forget email to Admin
(Task.Run → IEmailSender.SendEmailAsync)
          ↓
Redirect → Home/Index
```

#### View user roles
Admins can see each user's role. 

```
Admin → /Account/UserRoles (GET)
          ↓
[Authorize(Roles="Admin")]
          ↓
UserManager.Users (get all users)
          ↓
For each user:
   GetRolesAsync(user)
          ↓
Build model:
(User + IsUser + IsAdmin + IsCourtRequestor)
          ↓
ViewBag.AdminEmail loaded from config
          ↓
Return View (UserRoles.cshtml)
```

#### Change user roles
Admins can change user roles from User to Court Requestors. Superuser can create new admins. 

```
Admin submits role change
→ /Account/SetUserRole (POST)
          ↓
Find user by ID
          ↓
Check if user is "super admin"
(from config email)
          ↓
   ┌────────────────────┐
   │ Is super admin?    │
   └──────┬─────────────┘
          │Yes
          ↓
Redirect back (no change)

          │No
          ↓
Get current roles
          ↓
Define allowed roles:
["Admin", "User", "Court Requestors"]
          ↓
Remove conflicting roles
(except selected role)
          ↓
If role != "None"
   AddToRoleAsync(user, role)
          ↓
Redirect → UserRoles
```

### RecordItemsController
This is the main controller. Use it to search, manage digitization, physical administration, and auditing.

| Area                  | Actions                                                                      |
| --------------------- | ---------------------------------------------------------------------------- |
| Searching             | `Search`, `SearchRecords`, `CaseWorkerSearch`, `Details`                     |
| Digitization Workflow | `BoxDigitizationCheck`, `ShippedForDigitization`, `ReturnedFromDigitization` |
| Administration        | `List`, `Labels`, `DownloadCsv`                                              |
| Auditing & UI         | `CheckoutHistory`, `GetCheckedOutRecords`, `ClearPdfAlert`                   |
| Record lifecycle      | `CheckOut` (page), `RequestRecord`, `CancelRequest`, `ReadyForPickup`, `Checkout`, `CheckIn`, `ResetState` |

The record lifecycle actions are thin: they read the current user, call `IRecordStateService`, put the result message in `TempData["Message"]`, and redirect back to the `CheckOut` page. All the rules and emails live in the service. `ReadyForPickup`, `CheckIn` and `ResetState` are admin-only. The `CheckOut` view is at `Views/RecordItems/CheckOut.cshtml`.

### UploadController
Admin users can upload a .csv of records. RecordsMaster automatically generates barcode labels. Only one admin should upload at a time.

```
Admin uploads CSV
        ↓
Validate CSV rows
        ↓
Create RecordItemModel objects
        ↓
Generate barcodes
        ↓
Save records to database
        ↓
Generate PDF labels
        ↓
Save PDF temporarily
        ↓
Redirect to Record List
        ↓
User downloads PDF
```

### UpdateController
Processes a CSV file and updates records in the database based on barcode matches. Valid rows save even if some rows fail.

It supports:
- Bulk metadata updates
- Bulk checkout reassignment
- Automatic user creation
- Audit/history logging
- Email notifications

Fields you can update (defined in the UpdatableFields dictionary and selected by the user before uploading the CSV):

| Field        | Type       |
| ------------ | ---------- |
| Location     | String     |
| BoxNumber    | Integer    |
| Digitized    | Boolean    |
| ClosingDate  | Date       |
| DestroyDate  | Date       |
| Expunged     | Boolean    |
| CheckedOutTo | User Email |

Use the UpdateView and controller to update the database when:

1. A record is boxed (or re-boxed)
2. A record is digitized
3. A record is expunged 
4. A record is moved from one location to a different location
5. A record needs an updated closing date or destructio date. 

CheckedOutTo should be used incredibly rarely. It survives from the initial deployment when we assigned records to users and created their accounts at the same time. 

### PasswordResetController
Users can reset their passwords.

```
Request Email
   ↓
Generate Token + Email Link
   ↓
Validate Link
   ↓
Set New Password
```

### HomeController
- Gets requested records from DB
- Applies role-based filtering (Admin vs normal user)
- Loads password reset messages (if any)
- Fetches recent canceled checkout history (for admins)

### UserRecordsController
Uses the UserRecords view to show records checked out by the currently logged-in user. Admins can view all checked-out records for each user.

### LabelsController
Retrieves records from the database and sends them to PDFPrintService for download/printing. Attach the labels to the actual records. 

## 'Services' directory contains:
1. `RecordStateService`, the long-awaited record state machine. Before the state machine, the request process used two different controllers for checking records in and out. 
2. The email sender. This is flexible and may require configuration to work with your SMTP setup. I recommend spending several hours with the C# [SMTP class documentation](https://learn.microsoft.com/en-us/dotnet/api/system.net.mail.smtpclient?view=net-9.0). Then ragequit and decide to use [MailKit](https://github.com/jstedfast/mailkit). In fact, that's what the .NET documentation tells you to do.
3. Two PDF printing services:
   - `LabelPrintServices` is for development in Windows. Has no dependencies. 
   - `PDFPrintService` is cross-platform.

### RecordStateService (the state machine)
Records can only ever be in one status (or state). `Services/RecordStateService.cs` decides what state a record is in, which transitions are allowed, and who is allowed to make them. The state derives from the `CheckedOut`, `Requested` and `ReadyForPickup` flags plus `CheckedOutToId` by `RecordStateService.GetState`:

| State            | `CheckedOut` | `Requested` | `ReadyForPickup` | `CheckedOutToId` |
| ---------------- | ------------ | ----------- | ---------------- | ---------------- |
| Available        | false        | false       | false            | empty            |
| Requested        | false        | true        | false            | the requester    |
| Ready for Pickup | false        | true        | true             | the requester    |
| Checked Out      | true         | false       | false            | the holder       |

Any other combination is `Invalid`. An `Invalid` record can't be requested, checked out, checked in or reassigned. The only way out is an admin reset (see below).

```
                ┌──────────────────┐
                │    Available     │
                └────────┬─────────┘
                         │ RequestRecord (any user, record not expunged)
                         ▼
                ┌──────────────────┐
                │    Requested     │
                └───────┬──────────┘
                        │ ReadyForPickup (admin only, requester is emailed)
                        ▼
                ┌──────────────────┐
                │ Ready for Pickup │
                └───────┬──────────┘
                        │ Checkout (requester only, record not expunged)
                        ▼
                ┌──────────────────┐
                │   Checked Out    │
                └───────┬──────────┘
                        │ CheckIn (admin only)
                        ▼
                    Available

   CancelRequest:    Requested or ReadyForPickup → Available (requester or admin)
   Reassign:         Available or Checked Out → Checked Out to another user (admin only)
   ResetToAvailable: Invalid → Available (admin only)
```

Who can do what:

| Transition         | From                          | Who                              | Also refused when                                          |
| ------------------ | ----------------------------- | -------------------------------- | ---------------------------------------------------------- |
| `RequestRecord`    | Available                     | Any logged-in user               | The record is expunged                                     |
| `CancelRequest`    | Requested or Ready for Pickup | The requester, or an admin       | -                                                          |
| `ReadyForPickup`   | Requested                     | Admins only                      | The record is shipped for digitization and not yet returned |
| `Checkout`         | Ready for Pickup              | Only the requester               | The record is expunged, or no delivery option given        |
| `CheckIn`          | Checked Out                   | Admins only                      | -                                                          |
| `Reassign`         | Available or Checked Out      | Admins only                      | The record is expunged                                     |
| `ResetToAvailable` | Invalid                       | Admins only                      | -                                                          |

Things to know:
- The service enforces these rules itself. The controller passes in the current user's ID and the service checks it against the record's `CheckedOutToId` or the `Admin` role. The `[Authorize]` attributes on the controller and the buttons hidden in the views are a second layer, not the only one.
- A record must be requested, and then marked ready by an admin, before it can be checked out.
- Only the requester can check out. Admins can't check out somebody else's request, but they can cancel it (from the record's page). The history row then reads "Canceled by admin X for user Y" and the requester gets an email. Use this when the requester has left or never picks the record up. Requests don't expire on their own.
- A record that is at the digitization vendor (`ShippedForDigitization` and not `ReturnedFromDigitization`) can't be marked ready for pickup. Confirm the box's return on the box digitization page first. 
- A box can't be shipped while any record in it is checked out or has an open request.
- A record can't be marked expunged (via Update Records) while it is requested, ready for pickup, or checked out. Cancel the request or check the record in first. 
- Cannot checkout expunged records.
- The bulk "Checked Out To" update in `UpdateController` goes through `ReassignAsync`. Rows for records with an open request, an invalid state, or the expunged flag are reported as errors.
- `CheckIn` closes every open checkout row for the record and emails the user in `CheckedOutToId`. If there was no open row (imported data), it writes a return row so the history still shows the check-in.
- `ResetToAvailable` is the repair tool. The record's page shows a "Reset to Available" button to admins when the state is `Invalid`, and search results flag those records. The reset closes any open checkout rows and writes an audit row saying who reset it and what the flags were. It does not know where the physical record is, so check the shelf first. Records imported as checked out with no user are `Invalid` and need this.

Each method returns a `RecordTransitionResult` (`Succeeded`, `Message`, `CurrentState`). The service saves changes first and then sends emails. Canceled requests write a zero-length row to checkout history.

## 'Utilities' directory contains:
1. A class that reads CSV files.
2. A class that implements rudimentary pagination in the 'List' view of all records. Pagination is controlled by a key in the appsettings.json file.

## 'Data' directory contains:
1. The two AppDbContexts. One for SQLite and the other for Production SQL. That's why there are two different ways to run migrations for Development and Production, and why you need the --context flag.
2. 'SeedTestData' used to be part of AppDbContext. Now it sets up the admin users and the first seeded data.
3. 'CsvHelperMap' helps map uploaded .csv data to the model. You can use it to reconstruct the order of columns in the .csv file. It is also easier than managing the data in the controllers. This feels more like a utility but oh well.
