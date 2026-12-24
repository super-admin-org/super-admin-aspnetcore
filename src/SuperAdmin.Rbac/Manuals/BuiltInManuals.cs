namespace SuperAdmin.Rbac.Manuals;

/// <summary>
/// The manuals of the panel's own pages. A step's target is a hook of the page's view: an id, or a data attribute
/// such as <c>data-manual="save"</c>.
/// </summary>
internal static class BuiltInManuals
{
    private const string NewButton = "[data-manual=\"new\"]";
    private const string SearchBox = "[data-manual=\"search\"]";
    private const string RowActions = "[data-manual=\"row-actions\"]";
    private const string Pagination = "[data-manual=\"pagination\"]";

    private static ManualStep Save() => new("[data-manual=\"save\"]", "Press Save.", "Save চাপুন।");

    private static ManualStep Errors() => new(
        null,
        "A red message at the top of the form says what to fix.",
        "ফর্মের উপরে লাল লেখা থাকলে সেটি পড়ে ঠিক করুন।");

    private static ManualStep Pages() => new(Pagination, "Move between the pages of the list at its bottom.", "তালিকার নিচে এক পেজ থেকে আরেক পেজে যান।");

    private static ManualNeed Roles() => new(
        "auth/roles",
        "A user gets their pages through roles, so create the roles first.",
        "ইউজার রোলের মাধ্যমে পেজ খোলার অনুমতি পান, তাই আগে রোল তৈরি করুন।");

    private static ManualNeed Permissions() => new(
        "auth/permissions",
        "A role is a set of permissions, so create the permissions first.",
        "রোল হলো পারমিশনের সেট, তাই আগে পারমিশন তৈরি করুন।");

    /// <summary>New objects on each call: an application may change the lists of the options it gets.</summary>
    public static IEnumerable<(string Key, SuperAdminPages Group, PageManual Manual)> All()
    {
        yield return ("auth/login", SuperAdminPages.Account, new PageManual
        {
            Title = "Login",
            English = "Log in with the account an administrator gave you. A developer makes the first account with the command superadmin seed-admin.",
            Bangla = "প্রশাসকের দেওয়া অ্যাকাউন্ট দিয়ে লগইন করুন। প্রথম অ্যাকাউন্টটি ডেভেলপার superadmin seed-admin কমান্ড দিয়ে তৈরি করেন।",
            Steps =
            {
                new("#UserName", "Type your user name.", "আপনার ইউজারনেম লিখুন।"),
                new("#Password", "Type your password.", "আপনার পাসওয়ার্ড লিখুন।"),
                new("#RememberMe", "Tick Remember me to stay logged in on this computer.", "এই কম্পিউটারে লগইন থাকতে Remember me টিক দিন।"),
                new("[data-manual=\"login\"]", "Press Login. When your account uses two-factor sign-in, the next page asks for a code.", "Login চাপুন। অ্যাকাউন্টে টু-ফ্যাক্টর লগইন চালু থাকলে পরের পেজে একটি কোড চাইবে।"),
            },
            Docs = "login",
        });

        yield return ("auth/two-factor", SuperAdminPages.Account, new PageManual
        {
            Title = "Two-factor code",
            English = "Your account uses two-factor sign-in: prove that it is you with a code.",
            Bangla = "আপনার অ্যাকাউন্টে টু-ফ্যাক্টর লগইন চালু: কোড দিয়ে প্রমাণ করুন যে এটি আপনি।",
            Steps =
            {
                new("#TwoFactorCode", "Open your authenticator app and type the 6-digit code it shows. Lost your phone? Type one of the recovery codes you saved.", "অথেন্টিকেটর অ্যাপ খুলে সেখানে দেখানো ৬ সংখ্যার কোডটি লিখুন। ফোন হারিয়েছেন? সংরক্ষিত একটি রিকভারি কোড লিখুন।"),
                new("[data-manual=\"verify\"]", "Press Verify.", "Verify চাপুন।"),
            },
            Docs = "login",
        });

        yield return ("dashboard", SuperAdminPages.Management, new PageManual
        {
            Title = "Dashboard",
            English = "The dashboard is the first page after login.",
            Bangla = "লগইনের পরে প্রথম পেজ হলো ড্যাশবোর্ড।",
            Steps =
            {
                new("[data-manual=\"cards\"]", "The cards count the users, roles, permissions and menu items.", "কার্ডগুলো ইউজার, রোল, পারমিশন ও মেনু আইটেমের সংখ্যা দেখায়।"),
                new("[data-manual=\"access\"]", "Your access lists your own roles.", "Your access অংশে আপনার নিজের রোলগুলো দেখা যায়।"),
                new("[data-manual=\"recent\"]", "Recent operations shows the last changes that admins made.", "Recent operations অংশে অ্যাডমিনদের সর্বশেষ পরিবর্তনগুলো দেখা যায়।"),
                new("#sidebar", "Open the pages you may use from the menu on the left.", "বাঁয়ের মেনু থেকে আপনার অনুমতি থাকা পেজগুলো খুলুন।"),
                new("#sa-user-menu", "Your name, at the top right, opens your settings and Logout.", "উপরে ডানে আপনার নাম চাপলে নিজের সেটিংস ও লগআউট পাবেন।"),
            },
            Docs = "dashboard",
        });

        yield return ("auth/setting", SuperAdminPages.Account, new PageManual
        {
            Title = "Your profile",
            English = "Change your own name, email and picture.",
            Bangla = "নিজের নাম, ইমেইল ও ছবি বদলান।",
            Steps =
            {
                new("#Input_DisplayName", "Change your name.", "নাম বদলান।"),
                new("#Input_Email", "Type your email address.", "আপনার ইমেইল ঠিকানা লিখুন।"),
                new("#Input_AvatarUrl", "Type the address of a picture for your account.", "অ্যাকাউন্টের জন্য একটি ছবির ঠিকানা লিখুন।"),
                Save(),
                new("[data-manual=\"password\"]", "Press Change password to choose a new password.", "নতুন পাসওয়ার্ড দিতে Change password চাপুন।"),
                new("[data-manual=\"two-factor\"]", "Press Two-factor sign-in to protect your account with a code from your phone.", "ফোনের কোড দিয়ে অ্যাকাউন্ট সুরক্ষিত করতে Two-factor sign-in চাপুন।"),
            },
            Docs = "account",
        });

        yield return ("auth/setting/password", SuperAdminPages.Account, new PageManual
        {
            Title = "Change password",
            English = "Choose a new password for your own account.",
            Bangla = "নিজের অ্যাকাউন্টের জন্য নতুন পাসওয়ার্ড দিন।",
            Steps =
            {
                new("#CurrentPassword", "Type your current password.", "বর্তমান পাসওয়ার্ড লিখুন।"),
                new("#NewPassword", "Type the new password twice.", "নতুন পাসওয়ার্ড দুবার লিখুন।"),
                new("[data-manual=\"save\"]", "Press the button. Your other sessions are logged out.", "বাটনটি চাপুন। আপনার অন্য সেশনগুলো লগআউট হয়ে যাবে।"),
            },
            Docs = "account",
        });

        yield return ("auth/setting/two-factor", SuperAdminPages.Account, new PageManual
        {
            Title = "Two-factor sign-in",
            English = "Protect your account with a code from an authenticator app, such as Google Authenticator or Microsoft Authenticator.",
            Bangla = "Google Authenticator বা Microsoft Authenticator-এর মতো অ্যাপের কোড দিয়ে অ্যাকাউন্ট সুরক্ষিত করুন।",
            Steps =
            {
                new("[data-sa-qr]", "Scan the QR code with your authenticator app.", "অথেন্টিকেটর অ্যাপ দিয়ে QR কোডটি স্ক্যান করুন।"),
                new("#TwoFactorCode", "Type the code that the app shows, then press Turn on.", "অ্যাপে দেখানো কোড লিখে Turn on চাপুন।"),
                new("[data-sa-recovery-codes]", "Save the recovery codes somewhere safe. Each one logs you in once without your phone.", "রিকভারি কোডগুলো নিরাপদ জায়গায় রাখুন। প্রতিটি কোড দিয়ে ফোন ছাড়া একবার লগইন করা যায়।"),
                new("#CurrentPassword", "To make new recovery codes or turn two-factor sign-in off, type your password and press the button you need.", "নতুন রিকভারি কোড তৈরি করতে বা টু-ফ্যাক্টর বন্ধ করতে পাসওয়ার্ড লিখে প্রয়োজনীয় বাটনটি চাপুন।"),
            },
            Needs =
            {
                new("auth/panel", "The Panel settings choose whether two-factor sign-in is off, optional or required.", "টু-ফ্যাক্টর লগইন বন্ধ, ঐচ্ছিক না বাধ্যতামূলক, তা প্যানেল সেটিংস ঠিক করে।"),
            },
            Docs = "two-factor",
        });

        yield return ("auth/users", SuperAdminPages.Management, new PageManual
        {
            Title = "Users",
            English = "Users are the accounts that may log in to the panel. Their roles decide which pages they may open.",
            Bangla = "ইউজার হলো সেই অ্যাকাউন্টগুলো যারা প্যানেলে লগইন করতে পারে। তাদের রোল ঠিক করে তারা কোন পেজ খুলতে পারবে।",
            Steps =
            {
                new(NewButton, "Press New user to add an account.", "নতুন অ্যাকাউন্ট যোগ করতে New user চাপুন।"),
                new(SearchBox, "Type a name or an email address and press Enter to find a user.", "নাম বা ইমেইল লিখে Enter চাপলে ইউজার খুঁজে পাবেন।"),
                new(RowActions, "The eye shows what the user may open. The pencil changes their roles or password. The bin deletes the account.", "চোখ আইকনে দেখা যায় ইউজার কী খুলতে পারেন। পেনসিল দিয়ে রোল বা পাসওয়ার্ড বদলান। বিন অ্যাকাউন্টটি মুছে দেয়।"),
                new("[data-manual=\"hierarchy\"]", "Administrators: open Hierarchy settings to turn on the user tree, where a user also has the permissions and rows of the users below.", "প্রশাসকরা: ইউজার ট্রি চালু করতে Hierarchy settings খুলুন। এতে একজন ইউজার তার নিচের ইউজারদের পারমিশন ও সারিও পান।"),
                Pages(),
            },
            Needs = { Roles(), Permissions() },
            Docs = "users",
        });

        yield return ("auth/users/edit", SuperAdminPages.Management, new PageManual
        {
            Title = "Users: form",
            English = "Create an account, or change one.",
            Bangla = "অ্যাকাউন্ট তৈরি করুন, বা কোনো অ্যাকাউন্ট বদলান।",
            MorePaths = new[] { "auth/users/edit/{id}" },
            Steps =
            {
                new("#Input_UserName", "Type the user name that the person logs in with.", "যে ইউজারনেম দিয়ে ব্যক্তি লগইন করবেন সেটি লিখুন।"),
                new("#Input_DisplayName", "Type the person's name.", "ব্যক্তির নাম লিখুন।"),
                new("#Input_Password", "Type a password twice. When you edit, leave it empty to keep the old one.", "পাসওয়ার্ড দুবার লিখুন। এডিট করার সময় আগেরটি রাখতে ঘর খালি রাখুন।"),
                new("#Input_ParentId", "Choose the user above this one. Permissions and rows flow up to the parent, never down.", "এই ইউজারের উপরের ইউজার বেছে নিন। পারমিশন ও সারি উপরে প্যারেন্টের কাছে যায়, কখনো নিচে নয়।"),
                new("[data-manual=\"active\"]", "Switch Active off to stop the person from logging in, without deleting the account.", "অ্যাকাউন্ট না মুছে ব্যক্তির লগইন বন্ধ করতে Active বন্ধ করুন।"),
                new("[data-manual=\"roles\"]", "Tick the roles. The user may open what the roles' permissions allow.", "রোল টিক দিন। রোলের পারমিশন যা অনুমতি দেয়, ইউজার তা-ই খুলতে পারবেন।"),
                new("[data-manual=\"permissions\"]", "Tick permissions for this user alone, besides the roles' ones.", "রোলের পারমিশনের বাইরে শুধু এই ইউজারের জন্য পারমিশন টিক দিন।"),
                Save(),
                Errors(),
            },
            Needs = { Roles(), Permissions() },
            Docs = "users",
        });

        yield return ("auth/users/details/{id}", SuperAdminPages.Management, new PageManual
        {
            Title = "Users: access",
            English = "See what one user may open, and why.",
            Bangla = "একজন ইউজার কী খুলতে পারেন এবং কেন, তা দেখুন।",
            Steps =
            {
                new("[data-manual=\"account-actions\"]", "Unlock an account after too many wrong passwords, log the user out everywhere, or reset two-factor sign-in for a lost phone.", "বারবার ভুল পাসওয়ার্ডে লক হওয়া অ্যাকাউন্ট খুলুন, সব জায়গা থেকে লগআউট করান, বা ফোন হারালে টু-ফ্যাক্টর রিসেট করুন।"),
                new("[data-manual=\"permissions\"]", "The table lists each permission and the role that gives it.", "টেবিলে প্রতিটি পারমিশন ও সেটি কোন রোল থেকে এসেছে তা দেখা যায়।"),
                new("[data-manual=\"visible-menu\"]", "Visible menu is the menu as this user sees it.", "Visible menu হলো এই ইউজার যে মেনু দেখেন।"),
                new("[data-manual=\"url-tester\"]", "Type a path to check whether the user may open it.", "ইউজার কোনো পেজ খুলতে পারেন কিনা দেখতে পাথ লিখুন।"),
            },
            Docs = "users",
        });

        yield return ("auth/roles", SuperAdminPages.Management, new PageManual
        {
            Title = "Roles",
            English = "A role is a named set of permissions, such as Editor. Give roles to users.",
            Bangla = "রোল হলো পারমিশনের একটি নামযুক্ত সেট, যেমন Editor। ইউজারদের রোল দিন।",
            Steps =
            {
                new(NewButton, "Press New role to add a role.", "নতুন রোল যোগ করতে New role চাপুন।"),
                new(RowActions, "Edit a role to change its permissions. Every user with the role gets the change.", "পারমিশন বদলাতে রোল এডিট করুন। এই রোলের সব ইউজার পরিবর্তনটি পাবেন।"),
            },
            Needs = { Permissions() },
            Docs = "roles",
        });

        yield return ("auth/roles/edit", SuperAdminPages.Management, new PageManual
        {
            Title = "Roles: form",
            English = "Name the role and tick the permissions it gives.",
            Bangla = "রোলের নাম দিন এবং এটি যে পারমিশনগুলো দেবে সেগুলো টিক দিন।",
            MorePaths = new[] { "auth/roles/edit/{id}" },
            Steps =
            {
                new("#Input_Name", "Type the name that admins see, such as Editor.", "অ্যাডমিনরা যে নাম দেখবেন সেটি লিখুন, যেমন Editor।"),
                new("#Input_Slug", "Type a short slug, such as editor. Code uses it.", "একটি ছোট স্লাগ লিখুন, যেমন editor। কোডে এটি ব্যবহার হয়।"),
                new("#Input_Level", "Type the role's level. A higher number ranks higher: nobody changes users and roles above their own level.", "রোলের লেভেল লিখুন। বড় সংখ্যা মানে উঁচু পদ: নিজের লেভেলের উপরের ইউজার ও রোল কেউ বদলাতে পারে না।"),
                new("[data-manual=\"permissions\"]", "Tick the permissions that the role gives. The box beside a group's name ticks the whole group.", "রোলটি যে পারমিশনগুলো দেবে সেগুলো টিক দিন। গ্রুপের নামের পাশের বক্সটি পুরো গ্রুপ টিক দেয়।"),
                new("[data-manual=\"menu\"]", "Tick menu items only to hide them from every other role. Leave them empty otherwise.", "অন্য সব রোল থেকে লুকাতে চাইলে তবেই মেনু আইটেম টিক দিন। না হলে খালি রাখুন।"),
                Save(),
                Errors(),
            },
            Needs = { Permissions() },
            Docs = "roles",
        });

        yield return ("auth/permissions", SuperAdminPages.Management, new PageManual
        {
            Title = "Permissions",
            English = "A permission allows some HTTP methods on some addresses, such as GET on /admin/posts. Roles and users get permissions.",
            Bangla = "পারমিশন কিছু ঠিকানায় কিছু HTTP মেথড ব্যবহারের অনুমতি দেয়, যেমন /admin/posts-এ GET। রোল ও ইউজার পারমিশন পায়।",
            Steps =
            {
                new(NewButton, "Press New permission to add one.", "নতুন পারমিশন যোগ করতে New permission চাপুন।"),
                new("[data-manual=\"tester\"]", "Press URL tester to see which permissions open an address.", "কোনো ঠিকানা কোন পারমিশনে খোলে তা দেখতে URL tester চাপুন।"),
                new(SearchBox, "Search by slug or name, or choose a group.", "স্লাগ বা নাম দিয়ে খুঁজুন, বা একটি গ্রুপ বেছে নিন।"),
                new(RowActions, "Use the buttons of a row to edit or delete it. The permissions marked system cannot be deleted.", "কোনো সারি এডিট করতে বা মুছতে তার বাটনগুলো ব্যবহার করুন। system চিহ্নিত পারমিশন মোছা যায় না।"),
            },
            Needs =
            {
                new("auth/routes", "The page Routes lists the application's addresses and makes a permission from one.", "Routes পেজে অ্যাপ্লিকেশনের ঠিকানাগুলোর তালিকা থাকে, সেখান থেকে পারমিশন তৈরি করা যায়।"),
            },
            Docs = "permissions",
        });

        yield return ("auth/permissions/edit", SuperAdminPages.Management, new PageManual
        {
            Title = "Permissions: form",
            English = "Say which pages the permission opens.",
            Bangla = "পারমিশনটি কোন পেজগুলো খোলার অনুমতি দেয় তা লিখুন।",
            MorePaths = new[] { "auth/permissions/edit/{id}" },
            Steps =
            {
                new("#Name", "Type the name that admins see, such as Edit posts.", "অ্যাডমিনরা যে নাম দেখবেন সেটি লিখুন, যেমন Edit posts।"),
                new("#Slug", "Type a short slug, such as posts.edit.", "একটি ছোট স্লাগ লিখুন, যেমন posts.edit।"),
                new("#GroupName", "Type a group. The role form shows the permissions by group.", "একটি গ্রুপ লিখুন। রোলের ফর্মে পারমিশনগুলো গ্রুপ অনুযায়ী দেখায়।"),
                new("#RoutesText", "Type one rule per line: the methods, then the path, such as GET,POST /admin/posts. No methods allow every method. The * stands for any text.", "প্রতি লাইনে একটি নিয়ম লিখুন: আগে মেথড, পরে পাথ, যেমন GET,POST /admin/posts। মেথড না দিলে সব মেথড অনুমতি পায়। * যেকোনো লেখার জায়গা নেয়।"),
                Save(),
                Errors(),
            },
            Docs = "permissions",
        });

        yield return ("auth/permissions/test", SuperAdminPages.Management, new PageManual
        {
            Title = "URL tester",
            English = "Check which permissions open an address, and whether a user may open it.",
            Bangla = "কোনো ঠিকানা কোন পারমিশনে খোলে এবং কোনো ইউজার সেটি খুলতে পারেন কিনা দেখুন।",
            Steps =
            {
                new("[data-manual=\"path\"]", "Choose the method and type the path, such as /admin/posts/1/edit.", "মেথড বেছে নিন ও পাথ লিখুন, যেমন /admin/posts/1/edit।"),
                new("[data-manual=\"user\"]", "Choose a user to see whether they may open it.", "কোনো ইউজার এটি খুলতে পারেন কিনা দেখতে তাকে বেছে নিন।"),
                new("[data-manual=\"test\"]", "Press Test.", "Test চাপুন।"),
            },
            Docs = "permissions",
        });

        yield return ("auth/routes", SuperAdminPages.Management, new PageManual
        {
            Title = "Routes",
            English = "Every address of the application, and the permissions that open it. An address marked super admin only has no permission yet.",
            Bangla = "অ্যাপ্লিকেশনের সব ঠিকানা এবং যে পারমিশনগুলো সেগুলো খোলে। super admin only চিহ্নিত ঠিকানার এখনো কোনো পারমিশন নেই।",
            Steps =
            {
                new("[data-manual=\"scope\"]", "Switch this on to also list the addresses outside the panel.", "প্যানেলের বাইরের ঠিকানাগুলোও দেখতে এটি চালু করুন।"),
                new(RowActions, "The key makes a permission for the address. The bars add it to the menu.", "চাবি আইকন ঠিকানাটির জন্য পারমিশন তৈরি করে। বার আইকন এটি মেনুতে যোগ করে।"),
            },
            Docs = "routes",
        });

        yield return ("auth/menu", SuperAdminPages.Management, new PageManual
        {
            Title = "Menu",
            English = "The menu is the sidebar on the left. Add items, put items inside others, and choose who sees them.",
            Bangla = "মেনু হলো বাঁয়ের সাইডবার। আইটেম যোগ করুন, এক আইটেমের ভেতরে আরেকটি রাখুন, এবং কে দেখবে তা বেছে নিন।",
            Steps =
            {
                new(NewButton, "Press New item to add one.", "নতুন আইটেম যোগ করতে New item চাপুন।"),
                new("[data-sa-tree-handle]", "Drag an item by its handle to change the order. Drag it to the right to put it inside the item above it.", "হ্যান্ডেল ধরে আইটেম টেনে ক্রম বদলান। উপরের আইটেমের ভেতরে রাখতে ডানে টানুন।"),
                new("[data-sa-tree-save]", "Press Save order to keep the new order.", "নতুন ক্রম রাখতে Save order চাপুন।"),
                new(".sa-switch", "Switch an item off to hide it, and everything inside it, from the menu of every admin. Switch it on to show it again. This is saved at once.", "কোনো আইটেমের সুইচ বন্ধ করলে সেটি ও তার ভেতরের সবকিছু সব অ্যাডমিনের মেনু থেকে লুকিয়ে যায়। আবার দেখাতে সুইচ চালু করুন। এটি সাথে সাথে সেভ হয়।"),
                new("[data-sa-tree-toggle]", "Press Expand or Collapse to open or close every branch.", "সব শাখা খুলতে বা বন্ধ করতে Expand বা Collapse চাপুন।"),
            },
            Needs =
            {
                new("auth/roles", "An item can show to some roles only.", "কোনো আইটেম শুধু কিছু রোলকে দেখানো যায়।"),
                new("auth/permissions", "An item can need a permission. Admins without it don't see the item.", "আইটেমের জন্য পারমিশন লাগতে পারে। যাদের পারমিশন নেই তারা আইটেমটি দেখবেন না।"),
            },
            Docs = "menu",
        });

        yield return ("auth/menu/edit", SuperAdminPages.Management, new PageManual
        {
            Title = "Menu: form",
            English = "Add a menu item, or change one.",
            Bangla = "মেনু আইটেম যোগ করুন, বা কোনো আইটেম বদলান।",
            MorePaths = new[] { "auth/menu/edit/{id}" },
            Steps =
            {
                new("#Input_ParentId", "Choose the item that it is inside, or (root) for the top.", "কোন আইটেমের ভেতরে থাকবে বেছে নিন, বা উপরের স্তরের জন্য (root)।"),
                new("#Input_Title", "Type the title shown in the menu.", "মেনুতে যে টাইটেল দেখাবে সেটি লিখুন।"),
                new("#Input_Icon", "Choose an icon.", "একটি আইকন বেছে নিন।"),
                new("#Input_Url", "Type the page's path, such as /admin/posts, or a full address. Leave it empty for a heading with items inside.", "পেজের পাথ লিখুন, যেমন /admin/posts, বা পূর্ণ ঠিকানা। ভেতরে আইটেম রাখার শিরোনাম হলে খালি রাখুন।"),
                new("[data-manual=\"who\"]", "Choose who sees the item: the users who may open its page, those with a permission, or some roles.", "কে আইটেমটি দেখবে বেছে নিন: যারা পেজটি খুলতে পারেন, যাদের কোনো পারমিশন আছে, বা কিছু রোল।"),
                Save(),
                Errors(),
            },
            Needs =
            {
                new("auth/roles", "An item can show to some roles only.", "কোনো আইটেম শুধু কিছু রোলকে দেখানো যায়।"),
            },
            Docs = "menu",
        });

        yield return ("auth/logs", SuperAdminPages.Management, new PageManual
        {
            Title = "Operation log",
            English = "The operation log lists what admins did in the panel: who, on which page, when, and from where.",
            Bangla = "অপারেশন লগে প্যানেলে অ্যাডমিনদের কাজের তালিকা থাকে: কে, কোন পেজে, কখন ও কোথা থেকে।",
            Steps =
            {
                new(SearchBox, "Narrow the entries by user, method, path or IP address.", "ইউজার, মেথড, পাথ বা IP ঠিকানা দিয়ে এন্ট্রি ছেঁকে নিন।"),
                new("[data-manual=\"entries\"]", "The column Input shows what was sent. Passwords are never kept.", "Input কলামে কী পাঠানো হয়েছিল দেখা যায়। পাসওয়ার্ড কখনো রাখা হয় না।"),
                new("[data-manual=\"export\"]", "Press Export to download the entries of the filter as a spreadsheet file (CSV).", "ফিল্টারে থাকা এন্ট্রিগুলো স্প্রেডশিট ফাইল (CSV) হিসেবে ডাউনলোড করতে Export চাপুন।"),
                new("[data-manual=\"purge\"]", "Type a number of days and press Purge to delete older entries.", "দিনের সংখ্যা লিখে Purge চাপলে তার চেয়ে পুরনো এন্ট্রি মুছে যায়।"),
                Pages(),
            },
            Needs =
            {
                new("auth/panel", "The Panel settings choose what the log keeps: everything, only the changes, or nothing.", "লগে কী থাকবে—সবকিছু, শুধু পরিবর্তন, না কিছুই না—তা প্যানেল সেটিংস ঠিক করে।"),
            },
            Docs = "operation-log",
        });

        yield return ("auth/history", SuperAdminPages.Management, new PageManual
        {
            Title = "Change history",
            English = "The change history keeps the old and new values of everything admins change in the panel. Only administrators open it.",
            Bangla = "প্যানেলে অ্যাডমিনরা যা বদলান, তার আগের ও পরের মান চেঞ্জ হিস্ট্রিতে থাকে। শুধু প্রশাসকরা এটি খুলতে পারেন।",
            Steps =
            {
                new(SearchBox, "Find a change by the admin, the kind of change, the kind of record, its ID or the day.", "কে বদলেছেন, কী ধরনের পরিবর্তন, কী ধরনের রেকর্ড, তার আইডি বা দিন দিয়ে পরিবর্তন খুঁজুন।"),
                new(RowActions, "Press the eye to see the values before and after the change, and to roll it back.", "পরিবর্তনের আগের ও পরের মান দেখতে এবং পরিবর্তনটি ফিরিয়ে নিতে চোখ আইকন চাপুন।"),
                Pages(),
            },
            Docs = "change-history",
        });

        yield return ("auth/history/details/{id}", SuperAdminPages.Management, new PageManual
        {
            Title = "Change history: detail",
            English = "This page shows one change, field by field. You can put the old values back.",
            Bangla = "এই পেজে একটি পরিবর্তন ঘর ধরে ধরে দেখা যায়। আপনি আগের মান ফিরিয়ে আনতে পারেন।",
            Steps =
            {
                new("[data-manual=\"values\"]", "Compare the values before and after. A secret, such as a password, is never kept.", "আগের ও পরের মান মিলিয়ে দেখুন। পাসওয়ার্ডের মতো গোপন তথ্য কখনো রাখা হয় না।"),
                new("[data-manual=\"rollback\"]", "Press Roll back this change to put these old values back. When something changed again later, the page asks first.", "এই আগের মানগুলো ফিরিয়ে আনতে Roll back this change চাপুন। পরে আবার কিছু বদলে থাকলে পেজটি আগে জিজ্ঞেস করবে।"),
                new("[data-manual=\"rollback-all\"]", "Press Roll back the whole request to undo everything that was saved together, such as a deleted user with its roles.", "একসাথে সেভ হওয়া সবকিছু ফিরিয়ে নিতে Roll back the whole request চাপুন, যেমন মুছে ফেলা ইউজার ও তার রোল।"),
            },
            Docs = "change-history",
        });

        yield return ("auth/panel", SuperAdminPages.Management, new PageManual
        {
            Title = "Panel settings",
            English = "Settings for the whole panel and every admin.",
            Bangla = "পুরো প্যানেল ও সব অ্যাডমিনের জন্য সেটিংস।",
            Steps =
            {
                new("#Input_Title", "Change the panel's name.", "প্যানেলের নাম বদলান।"),
                new("#Input_TwoFactor", "Choose whether admins need two-factor sign-in.", "অ্যাডমিনদের টু-ফ্যাক্টর লগইন লাগবে কিনা বেছে নিন।"),
                new("#Input_OperationLog", "Choose what the operation log keeps.", "অপারেশন লগ কী রাখবে বেছে নিন।"),
                new("#Input_ShowManual", "Show or hide these user manuals.", "এই ইউজার ম্যানুয়ালগুলো দেখান বা লুকান।"),
                new("#Input_ShowPanelManuals", "Show or hide the manuals of the panel's own pages.", "প্যানেলের নিজস্ব পেজগুলোর ম্যানুয়াল দেখান বা লুকান।"),
                new("#Input_ShowProjectManuals", "Show or hide the manuals of the application's pages.", "অ্যাপ্লিকেশনের পেজগুলোর ম্যানুয়াল দেখান বা লুকান।"),
                new("#Input_ManualLanguage", "Choose the language of the manuals: English, Bangla, or both.", "ম্যানুয়ালের ভাষা বেছে নিন: ইংরেজি, বাংলা, বা দুটোই।"),
                new("[data-manual=\"hidden\"]", "Tick the pages that show no manual.", "যে পেজগুলোতে ম্যানুয়াল দেখাবে না সেগুলো টিক দিন।"),
                Save(),
            },
            Docs = "panel-settings",
        });

        yield return ("auth/templates", SuperAdminPages.Management, new PageManual
        {
            Title = "Templates",
            English = "A template is the look of the panel: its colours, cards and buttons. The pages stay the same.",
            Bangla = "টেমপ্লেট হলো প্যানেলের চেহারা: এর রং, কার্ড ও বাটন। পেজগুলো একই থাকে।",
            Steps =
            {
                new("[data-manual=\"template-default\"]", "Read which template the panel uses without a choice on this page.", "এই পেজে কিছু বেছে না নিলে প্যানেল কোন টেমপ্লেট ব্যবহার করে, তা পড়ুন।"),
                new("[data-manual=\"templates\"]", "Each card shows a small picture of a template. Active marks the one in use, Default the one of the configuration.", "প্রতিটি কার্ডে একটি টেমপ্লেটের ছোট ছবি আছে। Active মানে যেটি চালু আছে, Default মানে কনফিগারেশনের টেমপ্লেট।"),
                new("[data-manual=\"activate\"]", "Press Activate to use a template. It changes the look for every admin at once.", "কোনো টেমপ্লেট ব্যবহার করতে Activate চাপুন। এটি সাথে সাথে সব অ্যাডমিনের জন্য চেহারা বদলায়।"),
                new("[data-manual=\"template-reset\"]", "Press Use the default template to go back to the template of the configuration.", "কনফিগারেশনের টেমপ্লেটে ফিরে যেতে Use the default template চাপুন।"),
            },
            Docs = "templates",
        });
    }
}
