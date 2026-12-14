using Enhance.Api.Common;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Data;

/// <summary>
/// Four demo workspaces: two real-estate companies in Egypt and two in the United Arab Emirates, each with its own
/// staff accounts and its own small catalogue. Every name here is an invented demo brand, not a claim about a real
/// business, because the whole point is to show a visitor what a workspace looks like when it is not the first one.
///
/// It runs behind its own switch, <c>Seed:DemoTenants</c>, which is separate from <c>Seed:Enabled</c> and <b>off
/// everywhere unless someone turns it on</b>: the shipped <c>appsettings.json</c> sets it to false, and the code
/// treats a missing value as false. Production refuses it even when it is asked for, and logs the refusal. Ordinary
/// seeding cannot produce any of this, and this cannot touch the workspace the owner already has: it only ever
/// creates workspaces that are not there yet, and every row it writes is stamped with the demo tenant's own key.
/// Every demo slug starts with <see cref="SlugPrefix"/>.
///
/// The passwords are literals on purpose, and that is exactly why the switch is off by default: this file is in a
/// public repository, so anyone can read all sixteen of them. A real customer's platform must never carry an account
/// whose password is in the source. Turning this on is a deliberate act for a demonstration box, and the accounts it
/// creates are worth removing - the console's delete route marks the workspace and its people can no longer sign in -
/// the moment the demonstration is over.
/// </summary>
public static class DemoTenantSeed
{
    /// <summary>The switch this seeder lives behind. Read in <see cref="DatabaseInitializer"/>.</summary>
    public const string ConfigKey = "Seed:DemoTenants";

    /// <summary>
    /// Every demo workspace's slug starts with this. It is the marker that makes the demo rows findable in the
    /// database without guesswork: the four tenants are the rows whose slug starts with it, and every row they
    /// own carries their tenant key, so one predicate reaches the companies, their users, properties and projects.
    /// </summary>
    public const string SlugPrefix = "demo-";

    private static string DemoSlug(string name) => SlugPrefix + name;

    /// <summary>
    /// A workspace made by a real customer keeps out of the demo namespace. The prefix above is how a demo row is
    /// told apart from a real one, and a company genuinely called "Demo Builders" would otherwise land on the same
    /// prefix and make that answer a guess. Such a workspace gets a "ws-" in front and works exactly as before.
    /// </summary>
    public static string KeepOutOfDemoNamespace(string slug) =>
        slug.StartsWith(SlugPrefix, StringComparison.Ordinal) ? "ws-" + slug : slug;

    public static async Task SeedAsync(IServiceProvider sp, ILogger logger, CancellationToken ct = default)
    {
        var scopes = sp.GetRequiredService<IServiceScopeFactory>();
        await EnsureRolesAndLanguagesAsync(scopes, logger, ct);

        foreach (var company in Companies)
        {
            // One scope per workspace: its own DbContext, and its own tenant context, which is what stamps the
            // rows below with this workspace's key and keeps every query inside it.
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var tenantContext = scope.ServiceProvider.GetRequiredService<ITenantContext>();

            if (await db.Tenants.AnyAsync(t => t.Slug == company.Slug, ct))
            {
                logger.LogInformation("Demo workspace {Slug} already exists, leaving it alone", company.Slug);
                continue;
            }

            var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == "growth", ct)
                       ?? await db.Plans.OrderBy(p => p.SortOrder).FirstAsync(ct);

            var tenant = new Tenant { Slug = company.Slug, Name = company.Name, Plan = plan.Code, IsActive = true };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync(ct);

            tenantContext.Set(tenant);


            var now = DateTimeOffset.UtcNow;
            var billedInUsd = company.Currency == "AED";
            db.Subscriptions.Add(new Subscription
            {
                TenantId = tenant.Id,
                PlanId = plan.Id,
                Status = SubscriptionStatus.Active,
                Currency = billedInUsd ? "USD" : "EGP",
                Amount = billedInUsd ? plan.PriceUsd : plan.PriceEgp,
                StartedAt = now,
                CurrentPeriodStart = now,
                CurrentPeriodEnd = now.AddMonths(1)
            });
            await db.SaveChangesAsync(ct);

            var staff = new Dictionary<string, AppUser>(StringComparer.OrdinalIgnoreCase);
            foreach (var person in company.Users)
            {
                var email = $"{person.Mailbox}@{company.EmailDomain}";
                var user = new AppUser
                {
                    TenantId = tenant.Id,
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true,
                    FullName = person.FullName,
                    JobTitle = person.JobTitle
                };
                var created = await users.CreateAsync(user, person.Password);
                if (!created.Succeeded)
                {
                    logger.LogWarning("Demo user {Email} was refused: {Errors}", email,
                        string.Join("; ", created.Errors.Select(e => e.Description)));
                    continue;
                }

                await users.AddToRoleAsync(user, person.Role);
                staff[person.Mailbox] = user;
            }

            // A demo company is a workspace like any other: it gets the same page, menu, brand identity and first
            // team, managed by its admin, so it is editable and assignable the moment it exists.
            var demoAdmin = staff.Values.FirstOrDefault();
            await Features.Tenancy.WorkspaceDefaults.ApplyAsync(db, tenant.Id, company.Name, demoAdmin?.Id,
                demoAdmin?.FullName, ct);

            var project = new Project
            {
                Slug = await UniqueSlugAsync(Slugger.Create(company.Project.Name, "project"),
                    candidate => db.Projects.IgnoreQueryFilters().AnyAsync(p => p.Slug == candidate, ct)),
                Name = company.Project.Name,
                Description = company.Project.Description,
                City = company.Project.City,
                District = company.Project.District,
                Developer = company.Project.Developer,
                CompletionDate = company.Project.CompletionDate,
                Status = company.Project.Status,
                OwnerId = staff.GetValueOrDefault("sales")?.Id,
                IsPublished = true,
                IsFeatured = true
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync(ct);

            var translations = new List<Translation>();
            AddTranslations(translations, "project", project.Id, "name", company.Project.NameArabic);
            AddTranslations(translations, "project", project.Id, "description", company.Project.DescriptionArabic);

            var properties = new List<Property>();
            for (var i = 0; i < company.Properties.Length; i++)
            {
                var demo = company.Properties[i];
                // Both brokers carry properties, so the two of them are visible on the site and in the admin.
                var broker = staff.GetValueOrDefault(i % 2 == 0 ? "broker1" : "broker2")
                             ?? staff.GetValueOrDefault("sales");

                var property = new Property
                {
                    Slug = await UniqueSlugAsync(Slugger.Create(demo.Title, "property"),
                        candidate => db.Properties.IgnoreQueryFilters().AnyAsync(p => p.Slug == candidate, ct)),
                    Title = demo.Title,
                    Description = demo.Description,
                    Type = demo.Type,
                    Status = demo.Status,
                    Price = demo.Price,
                    Currency = company.Currency,
                    Bedrooms = demo.Bedrooms,
                    Bathrooms = demo.Bathrooms,
                    AreaSqm = demo.AreaSqm,
                    City = demo.City,
                    District = demo.District,
                    ProjectId = demo.InProject ? project.Id : null,
                    AgentId = broker?.Id,
                    IsFeatured = demo.Featured,
                    IsPublished = true
                };
                for (var f = 0; f < demo.Features.Length; f++)
                    property.Features.Add(new PropertyFeature { Label = demo.Features[f], SortOrder = f });

                db.Properties.Add(property);
                properties.Add(property);

                AddTranslations(translations, "property", property.Id, "title", demo.TitleArabic);
                AddTranslations(translations, "property", property.Id, "description", demo.DescriptionArabic);
            }

            db.Translations.AddRange(translations);
            await db.SaveChangesAsync(ct);

            logger.LogInformation(
                "Demo workspace {Slug} created: {Users} users, {Properties} properties, 1 project",
                company.Slug, staff.Count, properties.Count);
        }
    }

    private static void AddTranslations(List<Translation> translations, string ns, Guid entityId, string field, string value) =>
        translations.Add(new Translation
        {
            LanguageCode = "ar",
            Namespace = ns,
            EntityKey = entityId.ToString(),
            Field = field,
            Value = value
        });

    private static Task<string> UniqueSlugAsync(string baseSlug, Func<string, Task<bool>> exists) =>
        Slugger.UniqueAsync(baseSlug, exists);

    /// <summary>
    /// The demo workspaces need the three roles they hand out, and a translation row needs a language to point at.
    /// Ordinary seeding creates both; this fills the gap for the case where the demo switch is on by itself.
    /// </summary>
    private static async Task EnsureRolesAndLanguagesAsync(IServiceScopeFactory scopes, ILogger logger, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();

        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        foreach (var role in new[] { "Admin", "Manager", "Sales" })
        {
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole<Guid>(role) { Id = Guid.NewGuid() });
        }

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!await db.Languages.AnyAsync(ct))
        {
            db.Languages.AddRange(new List<Language>
            {
                new() { Code = "en", Name = "English", NativeName = "English", IsDefault = true, SortOrder = 1 },
                new() { Code = "ar", Name = "Arabic", NativeName = "العربية", IsRtl = true, SortOrder = 2 },
                new() { Code = "es", Name = "Spanish", NativeName = "Español", SortOrder = 3 },
                new() { Code = "de", Name = "German", NativeName = "Deutsch", SortOrder = 4 },
                new() { Code = "fr", Name = "French", NativeName = "Français", SortOrder = 5 }
            });
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Demo workspaces created the five languages they translate into");
            return;
        }

        if (!await db.Languages.AnyAsync(l => l.Code == "ar", ct))
        {
            db.Languages.Add(new Language { Code = "ar", Name = "Arabic", NativeName = "العربية", IsRtl = true, SortOrder = 2 });
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Demo workspaces added Arabic, which their translations need");
        }
    }

    private sealed record DemoUser(string Mailbox, string Role, string FullName, string JobTitle, string Password);

    private sealed record DemoProject(string Name, string NameArabic, string Description, string DescriptionArabic,
        string City, string District, string Developer, DateOnly CompletionDate, ProjectStatus Status);

    private sealed record DemoProperty(string Title, string TitleArabic, string Description, string DescriptionArabic,
        PropertyType Type, ListingStatus Status, decimal Price, int Bedrooms, int Bathrooms, double AreaSqm,
        string City, string District, bool InProject, bool Featured, string[] Features);

    private sealed record DemoCompany(string Slug, string Name, string NameArabic, string Currency, string EmailDomain,
        DemoProject Project, DemoProperty[] Properties, DemoUser[] Users);

    /// <summary>
    /// Two companies in Egypt and two in the United Arab Emirates. One symbol pair per company, so a password is
    /// recognisable at a glance as belonging to that company; inside a company the two brokers differ by number.
    /// </summary>
    private static readonly DemoCompany[] Companies =
    {
        new(
            Slug: DemoSlug("nile-crest"),
            Name: "Nile Crest Real Estate",
            NameArabic: "نايل كريست العقارية",
            Currency: "EGP",
            EmailDomain: DemoSlug("nile-crest") + ".example",
            Project: new DemoProject(
                "Nile Crest Gardens", "حدائق نايل كريست",
                "A residential development in the Fifth Settlement with gardens between the buildings and a shared clubhouse.",
                "مشروع سكني في التجمع الخامس بحدائق بين المباني وناد مشترك للسكان.",
                "New Cairo", "Fifth Settlement", "Nile Crest", new DateOnly(2027, 9, 1), ProjectStatus.Selling),
            Properties: new[]
            {
                new DemoProperty(
                    "Garden Villa in Fifth Settlement", "فيلا بحديقة في التجمع الخامس",
                    "A five-bedroom villa with a private garden and a swimming pool, inside a gated compound in the Fifth Settlement.",
                    "فيلا من خمس غرف نوم بحديقة خاصة ومسبح، داخل مجمع سكني مسور في التجمع الخامس.",
                    PropertyType.Villa, ListingStatus.Available, 14_500_000m, 5, 5, 520, "New Cairo", "Fifth Settlement",
                    true, true, new[] { "Private pool", "Private garden", "Covered parking" }),
                new DemoProperty(
                    "Nile View Apartment in Maadi", "شقة بإطلالة على النيل في المعادي",
                    "A three-bedroom apartment with a direct view of the Nile, in a building with a lift and a doorman.",
                    "شقة من ثلاث غرف نوم بإطلالة مباشرة على النيل، في مبنى به مصعد وبواب.",
                    PropertyType.Apartment, ListingStatus.Available, 6_200_000m, 3, 2, 175, "Cairo", "Maadi",
                    false, false, new[] { "Nile view", "Lift", "Doorman" }),
                new DemoProperty(
                    "Corner Townhouse in New Cairo", "تاون هاوس على ناصية في القاهرة الجديدة",
                    "A four-bedroom townhouse on a corner plot with its own garden, a separate entrance and covered parking.",
                    "تاون هاوس من أربع غرف نوم على ناصية بحديقة خاصة ومدخل مستقل وموقف سيارات مغطى.",
                    PropertyType.Townhouse, ListingStatus.Reserved, 9_800_000m, 4, 4, 310, "New Cairo", "Fifth Settlement",
                    true, false, new[] { "Corner plot", "Private garden", "Covered parking" }),
                new DemoProperty(
                    "Duplex with Private Garden in Rehab", "دوبلكس بحديقة خاصة في الرحاب",
                    "A three-bedroom duplex with a private garden and its own entrance, in a compound with a club and schools.",
                    "دوبلكس من ثلاث غرف نوم بحديقة خاصة ومدخل مستقل، في مجمع به ناد ومدارس.",
                    PropertyType.Duplex, ListingStatus.Available, 7_900_000m, 3, 3, 265, "New Cairo", "Al Rehab",
                    false, false, new[] { "Private garden", "Separate entrance", "Community club" }),
                new DemoProperty(
                    "Office Floor in Downtown Cairo", "طابق مكتبي في وسط القاهرة",
                    "A two hundred square metre office floor in downtown Cairo, finished and available immediately.",
                    "طابق مكتبي بمساحة مئتي متر مربع في وسط القاهرة، متشطب ومتاح فوراً.",
                    PropertyType.Office, ListingStatus.Available, 5_400_000m, 0, 2, 200, "Cairo", "Downtown",
                    false, false, new[] { "Fitted office", "Two bathrooms", "Lift" })
            },
            Users: new[]
            {
                new DemoUser("admin", "Admin", "Karim El Sharkawy", "Managing director", "Admin26!!"),
                new DemoUser("broker1", "Sales", "Hoda Fathy", "Broker", "Broker126!!"),
                new DemoUser("broker2", "Sales", "Sherif Amin", "Broker", "Broker226!!"),
                new DemoUser("sales", "Manager", "Nada Kamel", "Sales manager", "Sales26!!")
            }),

        new(
            Slug: DemoSlug("oasis-gate"),
            Name: "Oasis Gate Real Estate",
            NameArabic: "بوابة الواحة العقارية",
            Currency: "EGP",
            EmailDomain: DemoSlug("oasis-gate") + ".example",
            Project: new DemoProject(
                "Oasis Gate Corniche", "كورنيش بوابة الواحة",
                "A sea-facing development on the Alexandria corniche, with apartments and duplexes in two phases.",
                "مشروع يطل على البحر على كورنيش الإسكندرية، بشقق ودوبلكسات على مرحلتين.",
                "Alexandria", "Sidi Gaber", "Oasis Gate", new DateOnly(2028, 3, 1), ProjectStatus.ComingSoon),
            Properties: new[]
            {
                new DemoProperty(
                    "Sea View Apartment on the Corniche", "شقة بإطلالة على البحر على الكورنيش",
                    "A three-bedroom apartment with a full sea view, in a tower on the Alexandria corniche.",
                    "شقة من ثلاث غرف نوم بإطلالة كاملة على البحر، في برج على كورنيش الإسكندرية.",
                    PropertyType.Apartment, ListingStatus.Available, 4_800_000m, 3, 2, 160, "Alexandria", "Sidi Gaber",
                    true, true, new[] { "Sea view", "Lift", "Balcony" }),
                new DemoProperty(
                    "Villa in King Mariout", "فيلا في كينج مريوط",
                    "A five-bedroom villa with a large garden and a swimming pool on the desert road side of Alexandria.",
                    "فيلا من خمس غرف نوم بحديقة واسعة ومسبح على طريق الإسكندرية الصحراوي.",
                    PropertyType.Villa, ListingStatus.Available, 11_200_000m, 5, 4, 480, "Alexandria", "King Mariout",
                    false, false, new[] { "Private pool", "Large garden", "Staff room" }),
                new DemoProperty(
                    "Duplex in Smouha", "دوبلكس في سموحة",
                    "A three-bedroom duplex with a wide living room, in the Smouha district close to schools and shops.",
                    "دوبلكس من ثلاث غرف نوم بصالة واسعة، في حي سموحة قريب من المدارس والمحلات.",
                    PropertyType.Duplex, ListingStatus.Available, 5_600_000m, 3, 3, 240, "Alexandria", "Smouha",
                    false, false, new[] { "Wide living room", "Lift", "Covered parking" }),
                new DemoProperty(
                    "Apartment near Miami Beach", "شقة قريبة من شاطئ ميامي",
                    "A two-bedroom apartment a short walk from Miami beach, in a recent building with a lift.",
                    "شقة من غرفتي نوم على مسافة قصيرة من شاطئ ميامي، في مبنى حديث به مصعد.",
                    PropertyType.Apartment, ListingStatus.Available, 3_900_000m, 2, 2, 120, "Alexandria", "Miami",
                    false, false, new[] { "Near the beach", "Lift", "Balcony" }),
                new DemoProperty(
                    "Penthouse in San Stefano", "بنتهاوس في سان ستيفانو",
                    "A four-bedroom penthouse with a wide terrace overlooking the sea in the San Stefano district.",
                    "بنتهاوس من أربع غرف نوم بتراس واسع يطل على البحر في منطقة سان ستيفانو.",
                    PropertyType.Penthouse, ListingStatus.Available, 12_500_000m, 4, 4, 320, "Alexandria", "San Stefano",
                    false, true, new[] { "Sea view", "Roof terrace", "Two parking spaces" })
            },
            Users: new[]
            {
                new DemoUser("admin", "Admin", "Mostafa Abdel Rahman", "Managing director", "Admin26**"),
                new DemoUser("broker1", "Sales", "Yasmin Adel", "Broker", "Broker126**"),
                new DemoUser("broker2", "Sales", "Tamer Fikry", "Broker", "Broker226**"),
                new DemoUser("sales", "Manager", "Rania Sobhy", "Sales manager", "Sales26**")
            }),

        new(
            Slug: DemoSlug("marina-pearl"),
            Name: "Marina Pearl Properties",
            NameArabic: "لؤلؤة المارينا العقارية",
            Currency: "AED",
            EmailDomain: DemoSlug("marina-pearl") + ".example",
            Project: new DemoProject(
                "Marina Pearl Residences", "مساكن لؤلؤة المارينا",
                "A tower of apartments and penthouses in Dubai Marina with a shared pool, a gym and a marina promenade.",
                "برج من الشقق والبنتهاوس في دبي مارينا بمسبح مشترك وصالة رياضية وممشى على المارينا.",
                "Dubai", "Dubai Marina", "Marina Pearl", new DateOnly(2027, 12, 1), ProjectStatus.Selling),
            Properties: new[]
            {
                new DemoProperty(
                    "Marina View Apartment in Dubai Marina", "شقة بإطلالة على المارينا في دبي مارينا",
                    "A two-bedroom apartment with a marina view, in a tower with a pool and a gym.",
                    "شقة من غرفتي نوم بإطلالة على المارينا، في برج به مسبح وصالة رياضية.",
                    PropertyType.Apartment, ListingStatus.Available, 2_400_000m, 2, 3, 130, "Dubai", "Dubai Marina",
                    true, true, new[] { "Marina view", "Shared pool", "Gym" }),
                new DemoProperty(
                    "Office in Jumeirah Lakes Towers", "مكتب في أبراج بحيرات جميرا",
                    "A ninety-five square metre office in an office tower in Jumeirah Lakes Towers, ready to fit out.",
                    "مكتب بمساحة خمسة وتسعين متر مربع في برج مكاتب في أبراج بحيرات جميرا، جاهز للتجهيز.",
                    PropertyType.Office, ListingStatus.Available, 1_750_000m, 0, 2, 95, "Dubai", "Jumeirah Lakes Towers",
                    false, false, new[] { "Fitted office", "Metro nearby", "Two parking spaces" }),
                new DemoProperty(
                    "Apartment in Business Bay", "شقة في الخليج التجاري",
                    "A one-bedroom apartment in Business Bay, close to the financial centre and the canal promenade.",
                    "شقة بغرفة نوم واحدة في الخليج التجاري، قريبة من المركز المالي وممشى القناة.",
                    PropertyType.Apartment, ListingStatus.Available, 1_950_000m, 1, 2, 85, "Dubai", "Business Bay",
                    false, false, new[] { "Canal view", "Shared pool", "Gym" }),
                new DemoProperty(
                    "Villa on Palm Jumeirah", "فيلا في نخلة جميرا",
                    "A five-bedroom villa with a private beach and a pool on Palm Jumeirah.",
                    "فيلا من خمس غرف نوم بشاطئ خاص ومسبح على نخلة جميرا.",
                    PropertyType.Villa, ListingStatus.Available, 18_000_000m, 5, 6, 640, "Dubai", "Palm Jumeirah",
                    false, true, new[] { "Private beach", "Private pool", "Driver room" }),
                new DemoProperty(
                    "Apartment in Jumeirah Beach Residence", "شقة في جميرا بيتش ريزيدنس",
                    "A three-bedroom apartment with a sea view in Jumeirah Beach Residence, furnished and ready to move into.",
                    "شقة من ثلاث غرف نوم بإطلالة على البحر في جميرا بيتش ريزيدنس، مفروشة وجاهزة للسكن.",
                    PropertyType.Apartment, ListingStatus.Reserved, 3_100_000m, 3, 3, 165, "Dubai", "Jumeirah Beach Residence",
                    false, false, new[] { "Sea view", "Furnished", "Beach access" })
            },
            Users: new[]
            {
                new DemoUser("admin", "Admin", "Omar Al Marzouqi", "Managing director", "Admin26##"),
                new DemoUser("broker1", "Sales", "Layla Al Suwaidi", "Broker", "Broker126##"),
                new DemoUser("broker2", "Sales", "Rashid Al Nuaimi", "Broker", "Broker226##"),
                new DemoUser("sales", "Manager", "Fatima Al Zaabi", "Sales manager", "Sales26##")
            }),

        new(
            Slug: DemoSlug("falcon-dunes"),
            Name: "Falcon Dunes Real Estate",
            NameArabic: "كثبان الصقر العقارية",
            Currency: "AED",
            EmailDomain: DemoSlug("falcon-dunes") + ".example",
            Project: new DemoProject(
                "Falcon Dunes Villas", "فلل كثبان الصقر",
                "A completed gated community of villas in Khalifa City, handed over to its owners.",
                "مجمع سكني مسور من الفلل في مدينة خليفة، تم تسليمه لأصحابه.",
                "Abu Dhabi", "Khalifa City", "Falcon Dunes", new DateOnly(2025, 10, 1), ProjectStatus.Completed),
            Properties: new[]
            {
                new DemoProperty(
                    "Apartment on Al Reem Island", "شقة في جزيرة الريم",
                    "A two-bedroom apartment with a water view on Al Reem Island, in a tower with shared facilities.",
                    "شقة من غرفتي نوم بإطلالة على الماء في جزيرة الريم، في برج بمرافق مشتركة.",
                    PropertyType.Apartment, ListingStatus.Available, 1_450_000m, 2, 3, 120, "Abu Dhabi", "Al Reem Island",
                    false, false, new[] { "Water view", "Shared pool", "Gym" }),
                new DemoProperty(
                    "Apartment on Yas Island", "شقة في جزيرة ياس",
                    "A one-bedroom apartment on Yas Island, close to the island's leisure facilities.",
                    "شقة بغرفة نوم واحدة في جزيرة ياس، قريبة من مرافق الترفيه في الجزيرة.",
                    PropertyType.Apartment, ListingStatus.Available, 1_250_000m, 1, 2, 78, "Abu Dhabi", "Yas Island",
                    false, false, new[] { "Shared pool", "Gym", "Covered parking" }),
                new DemoProperty(
                    "Family Villa in Khalifa City", "فيلا عائلية في مدينة خليفة",
                    "A five-bedroom villa with a garden and parking for two cars in Khalifa City.",
                    "فيلا من خمس غرف نوم بحديقة وموقف لسيارتين في مدينة خليفة.",
                    PropertyType.Villa, ListingStatus.Available, 3_300_000m, 5, 5, 450, "Abu Dhabi", "Khalifa City",
                    true, true, new[] { "Private garden", "Two parking spaces", "Maid's room" }),
                new DemoProperty(
                    "Apartment in Saadiyat Island", "شقة في جزيرة السعديات",
                    "A three-bedroom apartment on Saadiyat Island, close to the museums and the beach.",
                    "شقة من ثلاث غرف نوم في جزيرة السعديات، قريبة من المتاحف والشاطئ.",
                    PropertyType.Apartment, ListingStatus.Available, 2_600_000m, 3, 3, 175, "Abu Dhabi", "Saadiyat Island",
                    false, false, new[] { "Beach access", "Shared pool", "Gym" }),
                new DemoProperty(
                    "Townhouse on Al Raha Beach", "تاون هاوس في شاطئ الراحة",
                    "A four-bedroom townhouse with a sea view on Al Raha Beach.",
                    "تاون هاوس من أربع غرف نوم بإطلالة على البحر في شاطئ الراحة.",
                    PropertyType.Townhouse, ListingStatus.Sold, 2_900_000m, 4, 4, 260, "Abu Dhabi", "Al Raha Beach",
                    false, false, new[] { "Sea view", "Private garden", "Covered parking" })
            },
            Users: new[]
            {
                new DemoUser("admin", "Admin", "Khalid Al Hammadi", "Managing director", "Admin26@@"),
                new DemoUser("broker1", "Sales", "Aisha Al Mansoori", "Broker", "Broker126@@"),
                new DemoUser("broker2", "Sales", "Saeed Al Dhaheri", "Broker", "Broker226@@"),
                new DemoUser("sales", "Manager", "Noura Al Hosani", "Sales manager", "Sales26@@")
            })
    };
}
