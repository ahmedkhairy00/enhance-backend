using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Media;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Data;

public static class SeedData
{
    public static async Task SeedAsync(IServiceProvider sp, IConfiguration config, ILogger logger, CancellationToken ct = default)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var roles = sp.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var users = sp.GetRequiredService<UserManager<AppUser>>();
        var tenants = sp.GetRequiredService<TenantStore>();
        var tenantContext = sp.GetRequiredService<ITenantContext>();
        var mediaService = sp.GetRequiredService<MediaService>();
        var images = sp.GetRequiredService<ImagePipeline>();

        foreach (var role in new[] { "Admin", "Manager", "Sales", "Editor", "Customer" })
        {
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole<Guid>(role) { Id = Guid.NewGuid() });
        }

        var tenant = await tenants.GetDefaultAsync(ct);
        if (tenant is null)
        {
            tenant = new Tenant { Slug = config["Tenancy:DefaultSlug"] ?? "enhance", Name = "Enhance", Plan = "standard" };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync(ct);
        }
        tenantContext.Set(tenant);

        // Plans and the tenant subscription. Idempotent, so an existing database picks them up too.
        if (!await db.Plans.AnyAsync(ct))
        {
            var starter = new Plan
            {
                Code = "starter", Name = "Starter", SortOrder = 1,
                Description = "One office getting its catalogue online.",
                PriceEgp = 2900, PriceUsd = 59, IntervalMonths = 1,
                MaxProperties = 50, MaxProjects = 5, MaxUsers = 3, MaxStorageMb = 5000, MaxLanguages = 2,
                AllowsCampaigns = false, AllowsCustomDomain = false,
                Features = new List<PlanFeature>
                {
                    new() { Label = "Public site with your own content", SortOrder = 1 },
                    new() { Label = "Media pipeline to WebP", SortOrder = 2 },
                    new() { Label = "Arabic and English", SortOrder = 3 },
                    new() { Label = "Enquiry inbox", SortOrder = 4 },
                    new() { Label = "Email campaigns", IsIncluded = false, SortOrder = 5 },
                    new() { Label = "Custom domain", IsIncluded = false, SortOrder = 6 }
                }
            };
            var growth = new Plan
            {
                Code = "growth", Name = "Growth", SortOrder = 2,
                Description = "A team selling every day, with reporting.",
                PriceEgp = 7900, PriceUsd = 159, IntervalMonths = 1,
                MaxProperties = 500, MaxProjects = 40, MaxUsers = 15, MaxStorageMb = 50000, MaxLanguages = 5,
                AllowsCampaigns = true, AllowsCustomDomain = true,
                Features = new List<PlanFeature>
                {
                    new() { Label = "Everything in Starter", SortOrder = 1 },
                    new() { Label = "Five languages with RTL", SortOrder = 2 },
                    new() { Label = "Roles, permissions and reports", SortOrder = 3 },
                    new() { Label = "Email campaigns with unsubscribe", SortOrder = 4 },
                    new() { Label = "Custom domain", SortOrder = 5 },
                    new() { Label = "Dedicated database", IsIncluded = false, SortOrder = 6 }
                }
            };
            var scale = new Plan
            {
                Code = "scale", Name = "Scale", SortOrder = 3,
                Description = "Several branches, heavy media, your own database.",
                PriceEgp = 19900, PriceUsd = 399, IntervalMonths = 1,
                MaxProperties = 5000, MaxProjects = 200, MaxUsers = 60, MaxStorageMb = 250000, MaxLanguages = 12,
                AllowsCampaigns = true, AllowsCustomDomain = true,
                Features = new List<PlanFeature>
                {
                    new() { Label = "Everything in Growth", SortOrder = 1 },
                    new() { Label = "Dedicated database per tenant", SortOrder = 2 },
                    new() { Label = "Branch level reporting", SortOrder = 3 },
                    new() { Label = "Priority support", SortOrder = 4 },
                    new() { Label = "Onboarding and data import", SortOrder = 5 }
                }
            };

            db.Plans.AddRange(starter, growth, scale);
            db.Subscriptions.Add(new Subscription
            {
                TenantId = tenant.Id,
                Plan = growth,
                PlanId = growth.Id,
                Status = SubscriptionStatus.Active,
                Currency = "EGP",
                Amount = growth.PriceEgp,
                StartedAt = DateTimeOffset.UtcNow,
                CurrentPeriodStart = DateTimeOffset.UtcNow,
                CurrentPeriodEnd = DateTimeOffset.UtcNow.AddMonths(1)
            });
            await db.SaveChangesAsync(ct);
        }

        if (await db.Languages.AnyAsync(ct))
        {
            logger.LogInformation("Seed data already present, skipping");
            return;
        }

        var languages = new List<Language>
        {
            new() { Code = "en", Name = "English", NativeName = "English", IsDefault = true, SortOrder = 1 },
            new() { Code = "ar", Name = "Arabic", NativeName = "العربية", IsRtl = true, SortOrder = 2 },
            new() { Code = "es", Name = "Spanish", NativeName = "Español", SortOrder = 3 },
            new() { Code = "de", Name = "German", NativeName = "Deutsch", SortOrder = 4 },
            new() { Code = "fr", Name = "French", NativeName = "Français", SortOrder = 5 }
        };
        db.Languages.AddRange(languages);

        var admin = new AppUser
        {
            UserName = config["Seed:AdminEmail"] ?? "admin@enhance.local",
            Email = config["Seed:AdminEmail"] ?? "admin@enhance.local",
            FullName = config["Seed:AdminFullName"] ?? "Admin",
            JobTitle = "Managing director",
            EmailConfirmed = true
        };
        // Outside development the admin password must be supplied. A literal fallback would hand anyone
        // who turns seeding on a working admin account with a password that is in the repository.
        var adminPassword = config["Seed:AdminPassword"];
        if (string.IsNullOrWhiteSpace(adminPassword))
        {
            if (!sp.GetRequiredService<IHostEnvironment>().IsDevelopment())
                throw new InvalidOperationException("Seed:AdminPassword must be set before seeding outside Development.");
            adminPassword = "Enhance2026!";
        }

        var created = await users.CreateAsync(admin, adminPassword);
        if (created.Succeeded) await users.AddToRoleAsync(admin, "Admin");
        else logger.LogWarning("Admin seed failed: {Errors}", string.Join("; ", created.Errors.Select(e => e.Description)));

        var agent = new AppUser
        {
            UserName = "sara@enhance.local",
            Email = "sara@enhance.local",
            FullName = "Sara Mansour",
            JobTitle = "Senior property advisor",
            EmailConfirmed = true
        };
        if ((await users.CreateAsync(agent, "Enhance2026!")).Succeeded) await users.AddToRoleAsync(agent, "Sales");

        var manager = new AppUser
        {
            UserName = "omar@enhance.local",
            Email = "omar@enhance.local",
            FullName = "Omar Fahmy",
            JobTitle = "Sales manager",
            EmailConfirmed = true
        };
        if ((await users.CreateAsync(manager, "Enhance2026!")).Succeeded) await users.AddToRoleAsync(manager, "Manager");

        var editor = new AppUser
        {
            UserName = "mona@enhance.local",
            Email = "mona@enhance.local",
            FullName = "Mona Adel",
            JobTitle = "Content editor",
            EmailConfirmed = true
        };
        if ((await users.CreateAsync(editor, "Enhance2026!")).Succeeded) await users.AddToRoleAsync(editor, "Editor");

        var settings = new List<SiteSetting>
        {
            new() { Key = "brand.name", Value = "Enhance", Group = "brand" },
            new() { Key = "brand.tagline", Value = "Luxury property, handled properly", Group = "brand" },
            new() { Key = "brand.legalName", Value = "Enhance Real Estate", Group = "brand" },
            new() { Key = "contact.email", Value = "hello@enhance.example", Group = "contact" },
            new() { Key = "contact.phone", Value = "+20 100 000 0000", Group = "contact" },
            new() { Key = "contact.whatsapp", Value = "+20 100 000 0000", Group = "contact" },
            new() { Key = "contact.address", Value = "New Cairo, Cairo, Egypt", Group = "contact" },
            new() { Key = "contact.hours", Value = "Sun to Thu, 10:00 to 19:00", Group = "contact" },
            new() { Key = "footer.note", Value = "Registered brokerage. Prices exclude transfer fees.", Group = "footer" }
        };
        db.SiteSettings.AddRange(settings);

        var nav = new List<NavItem>
        {
            new() { Label = "Home", Url = "/", SortOrder = 1 },
            new() { Label = "Properties", Url = "/properties", SortOrder = 2 },
            new() { Label = "Projects", Url = "/projects", SortOrder = 3 },
            new() { Label = "What we offer", Url = "/offering", SortOrder = 4 },
            new() { Label = "Contact", Url = "/contact", SortOrder = 5 }
        };
        db.NavItems.AddRange(nav);

        var home = new SitePage { Slug = "home", Title = "Enhance - Luxury real estate", MetaDescription = "Curated villas, penthouses and apartments across Egypt, with media that does the property justice." };
        var offering = new SitePage { Slug = "offering", Title = "What we offer", MetaDescription = "The product behind the site: property catalogue, media pipeline, client pipeline and multi-language content." };

        var hero = Section(home, "hero", SectionKind.Hero, "LUXURY REAL ESTATE", "Find a home that matches the way you live",
            "A curated catalogue of villas, penthouses and apartments, with verified pricing and media you can trust.", null,
            "Browse properties", "/properties");
        hero.Items.Add(new SectionItem { Title = "Verified listings", Body = "Every property is inspected before it is published.", Value = "01" });
        hero.Items.Add(new SectionItem { Title = "Direct advisors", Body = "You talk to the advisor who knows the building.", Value = "02" });
        hero.Items.Add(new SectionItem { Title = "Clear pricing", Body = "Price, fees and payment plan stated up front.", Value = "03" });

        var featured = Section(home, "featured", SectionKind.FeaturedProperties, "SELECTED HOMES", "Featured properties",
            "Hand-picked this week from the catalogue.", null, "View all properties", "/properties");

        var projectsSection = Section(home, "projects", SectionKind.Projects, "DEVELOPMENTS", "Landmark projects",
            "New developments we represent, with availability and completion dates.", null, "See all projects", "/projects");

        var offeringTeaser = Section(home, "offering-teaser", SectionKind.Offering, "WHAT WE OFFER", "One platform for property, media and clients",
            "The same application runs the public site, the media pipeline and the admin back office. Nothing is typed twice, and nothing is hardcoded in the page.", null,
            "How it works", "/offering");
        offeringTeaser.Items.Add(new SectionItem { Title = "Property catalogue", Body = "Properties, projects, features and media with real relations, not a flat table.", Icon = "home", Value = "01" });
        offeringTeaser.Items.Add(new SectionItem { Title = "Media pipeline", Body = "Every upload is converted to WebP at five widths with a low-quality placeholder.", Icon = "image", Value = "02" });
        offeringTeaser.Items.Add(new SectionItem { Title = "Client pipeline", Body = "Enquiries land in the admin inbox with the property attached.", Icon = "users", Value = "03" });
        offeringTeaser.Items.Add(new SectionItem { Title = "Five languages", Body = "Content is translated in the database, not in the template.", Icon = "globe", Value = "04" });

        var stats = Section(home, "stats", SectionKind.Stats, null, "The catalogue today", null, null, null, null);
        stats.Items.Add(new SectionItem { Value = "8", Label = "Properties" });
        stats.Items.Add(new SectionItem { Value = "3", Label = "Projects" });
        stats.Items.Add(new SectionItem { Value = "5", Label = "Languages" });
        stats.Items.Add(new SectionItem { Value = "48h", Label = "Median time to first reply" });

        var testimonials = Section(home, "testimonials", SectionKind.Testimonials, "CLIENTS", "What clients say", null, null, null, null);
        testimonials.Items.Add(new SectionItem { Title = "Nour H.", Label = "Bought in Sheikh Zayed", Body = "The advisor knew the compound, the fees and the paperwork. No surprises at signing." });
        testimonials.Items.Add(new SectionItem { Title = "Karim A.", Label = "Sold in New Cairo", Body = "The photos and the floor plan were ready before the first viewing, so viewings were serious." });
        testimonials.Items.Add(new SectionItem { Title = "Laila S.", Label = "Rented in Zamalek", Body = "Everything was in writing before I paid a deposit. That is rare here." });

        var cta = Section(home, "cta", SectionKind.Cta, null, "Tell us what you are looking for", "Send the brief and an advisor replies within one working day.", null, "Talk to an advisor", "/contact");
        var contact = Section(home, "contact", SectionKind.Contact, "CONTACT", "Start a conversation", "Leave your details and we will call you back.", null, null, null);

        var offIntro = Section(offering, "intro", SectionKind.Hero, "THE PRODUCT", "The site you are looking at is the product",
            "Enhance is a property platform: a public catalogue, a media pipeline, an admin back office and a translation layer, all in one application.", null, "See the catalogue", "/properties");
        var problem = Section(offering, "problem", SectionKind.RichText, "THE PROBLEM", "Property sites are brochures that go stale",
            "Listings live in a spreadsheet, photos are re-uploaded by hand, the Arabic version is a copy of the English one, and the enquiry lands in an inbox nobody owns. Every change needs a developer.", null, null, null);
        var solution = Section(offering, "solution", SectionKind.RichText, "WHAT WE BUILT", "One data model, one pipeline, one admin",
            "Properties and projects are real entities with relations. Media is processed once into five widths and served from object storage. Content and translations live in the database, so the site changes without a deploy. The admin sees every record and can email the whole audience in one action.", null, null, null);
        var offerItems = Section(offering, "what-you-get", SectionKind.Offering, "WHAT YOU GET", "Four things, working end to end", null, null, null, null);
        offerItems.Items.Add(new SectionItem { Title = "Catalogue and search", Body = "Filter by type, city, price and bedrooms; every listing has its own page and URL.", Value = "01" });
        offerItems.Items.Add(new SectionItem { Title = "Media that stays light", Body = "WebP variants at 400, 800, 1200, 1600 and 2400 pixels, plus a 24 pixel placeholder that loads instantly.", Value = "02" });
        offerItems.Items.Add(new SectionItem { Title = "Admin back office", Body = "Every property, project, lead, user and campaign in one place, with a single email to the whole audience.", Value = "03" });
        offerItems.Items.Add(new SectionItem { Title = "Five languages, one schema", Body = "Arabic, English, Spanish, German and French today; a sixth language is a row, not a migration.", Value = "04" });
        var howItWorks = Section(offering, "how-it-works", SectionKind.Stats, "UNDER THE HOOD", "What runs it", null, null, null, null);
        howItWorks.Items.Add(new SectionItem { Value = ".NET 10", Label = "API, EF Core, SQL Server" });
        howItWorks.Items.Add(new SectionItem { Value = "Angular 21", Label = "Design system, tokens, RTL" });
        howItWorks.Items.Add(new SectionItem { Value = "WebP", Label = "Five widths per image" });
        howItWorks.Items.Add(new SectionItem { Value = "Multi-tenant", Label = "One database, isolated by tenant key" });
        var offCta = Section(offering, "cta", SectionKind.Cta, null, "Want this for your company?", "It can run as your site, on your domain, in your language.", null, "Talk to us", "/contact");

        db.SitePages.AddRange(home, offering);

        var projectAurora = new Project { Slug = "aurora-residences", Name = "Aurora Residences", Description = "Ninety apartments and duplexes around a central garden in New Cairo, delivered in phases.", City = "New Cairo", District = "Fifth Settlement", Developer = "Aurora Development", CompletionDate = new DateOnly(2027, 6, 1), Status = ProjectStatus.Selling, IsFeatured = true };
        var projectMarina = new Project { Slug = "marina-heights", Name = "Marina Heights", Description = "Sea-facing chalets and penthouses on the North Coast with a private beach and marina.", City = "North Coast", District = "Sidi Heneish", Developer = "Marina Group", CompletionDate = new DateOnly(2026, 8, 1), Status = ProjectStatus.Selling, IsFeatured = true };
        var projectGrove = new Project { Slug = "the-grove", Name = "The Grove", Description = "Twenty-eight standalone villas on a gated site in Sheikh Zayed, completed and handed over.", City = "Sheikh Zayed", District = "Zayed 2000", Developer = "Grove Estates", CompletionDate = new DateOnly(2025, 11, 1), Status = ProjectStatus.Completed };
        // Each development has one owner, and enquiries on its units go to them before the unit's own advisor.
        // The Grove is deliberately left without an owner so the fallback can be seen working.
        projectAurora.OwnerId = manager.Id;
        projectMarina.OwnerId = manager.Id;
        db.Projects.AddRange(projectAurora, projectMarina, projectGrove);

        var properties = new List<Property>
        {
            NewProperty("Palm Hills Villa", "A five-bedroom villa with a private pool, a landscaped garden and a roof terrace, ten minutes from Sheikh Zayed's main gate.", PropertyType.Villa, ListingStatus.Available, 18_500_000m, 5, 6, 620, "Sheikh Zayed", "Palm Hills", projectGrove, agent, true),
            NewProperty("Nile View Penthouse", "A full-floor penthouse with a 60 square metre terrace facing the Nile, in a 2019 building with two lifts and a doorman.", PropertyType.Penthouse, ListingStatus.Available, 24_000_000m, 4, 4, 410, "Cairo", "Zamalek", null, agent, true),
            NewProperty("Mivida Townhouse", "A four-bedroom townhouse in Mivida with a private garden, covered parking and access to the community club.", PropertyType.Townhouse, ListingStatus.Reserved, 12_900_000m, 4, 4, 380, "New Cairo", "Mivida", projectAurora, agent, false),
            NewProperty("Hyde Park Duplex", "A three-bedroom duplex with a double-height living room and a private entrance, ready to move.", PropertyType.Duplex, ListingStatus.Available, 9_750_000m, 3, 3, 290, "New Cairo", "Hyde Park", projectAurora, agent, false),
            NewProperty("Hacienda Bay Chalet", "A three-bedroom chalet a two minute walk from the beach, sold furnished with the management contract in place.", PropertyType.Chalet, ListingStatus.Available, 7_400_000m, 3, 3, 165, "North Coast", "Hacienda Bay", projectMarina, agent, true),
            NewProperty("Downtown Office Floor", "A 210 square metre office floor in the New Capital's downtown district, fitted and available immediately.", PropertyType.Office, ListingStatus.Available, 6_200_000m, 0, 2, 210, "New Administrative Capital", "Downtown", null, agent, false),
            NewProperty("Waterway Apartment", "A three-bedroom apartment overlooking the Waterway promenade, with a shared pool and gym.", PropertyType.Apartment, ListingStatus.Sold, 5_300_000m, 3, 2, 180, "Sheikh Zayed", "Waterway", null, agent, false),
            NewProperty("Zayed Regency Villa", "A four-bedroom villa on a corner plot with a garden on three sides and a separate staff room.", PropertyType.Villa, ListingStatus.Available, 15_200_000m, 4, 5, 540, "Sheikh Zayed", "Zayed Regency", projectGrove, agent, false)
        };
        db.Properties.AddRange(properties);

        var leadSeeds = new[]
        {
            ("Omar Fathy", "omar.fathy@example.com", "+20 100 111 2233", "Interested in the Palm Hills villa. Is the price negotiable?", LeadStatus.New, 0),
            ("Mariam Adel", "mariam.adel@example.com", "+20 101 222 3344", "Can I see the penthouse on Saturday morning?", LeadStatus.Contacted, 1),
            ("Youssef Ibrahim", "youssef.i@example.com", "+20 102 333 4455", "Looking for a chalet in Hacienda Bay, cash purchase.", LeadStatus.Qualified, 4),
            ("Hana Samir", "hana.samir@example.com", null, "Do you have anything in Mivida under 13 million?", LeadStatus.New, 2),
            ("Tarek Nabil", "tarek.nabil@example.com", "+20 106 444 5566", "I want to list my apartment with you. Who do I talk to?", LeadStatus.New, 6),
            ("Dina Mostafa", "dina.mostafa@example.com", "+20 109 555 6677", "Requested a viewing for the duplex next week.", LeadStatus.Closed, 3)
        };
        foreach (var (name, email, phone, message, status, propertyIndex) in leadSeeds)
        {
            db.Leads.Add(new Lead
            {
                Name = name,
                Email = email,
                Phone = phone,
                Message = message,
                Status = status,
                Source = "website",
                PropertyId = propertyIndex < properties.Count ? properties[propertyIndex].Id : null,
                CreatedAt = DateTimeOffset.UtcNow.AddDays(-Random.Shared.Next(1, 20))
            });
        }

        var translations = new List<Translation>();
        void Tr(string lang, string ns, string key, string field, string value) =>
            translations.Add(new Translation { LanguageCode = lang, Namespace = ns, EntityKey = key, Field = field, Value = value });

        foreach (var setting in settings.Where(s => s.Key is "brand.tagline" or "contact.address" or "contact.hours"))
        {
            if (setting.Key == "brand.tagline") Tr("ar", "setting", setting.Key, "value", "عقارات فاخرة، بتعامل محترم");
            if (setting.Key == "contact.address") Tr("ar", "setting", setting.Key, "value", "القاهرة الجديدة، القاهرة، مصر");
            if (setting.Key == "contact.hours") Tr("ar", "setting", setting.Key, "value", "الأحد إلى الخميس، ١٠ ص إلى ٧ م");
            if (setting.Key == "brand.tagline") Tr("es", "setting", setting.Key, "value", "Propiedades de lujo, bien gestionadas");
            if (setting.Key == "brand.tagline") Tr("de", "setting", setting.Key, "value", "Luxusimmobilien, richtig verwaltet");
            if (setting.Key == "brand.tagline") Tr("fr", "setting", setting.Key, "value", "Immobilier de luxe, bien géré");
        }

        var navArabic = new[] { "الرئيسية", "العقارات", "المشاريع", "إحنا بنقدم إيه", "اتصل بنا" };
        var navSpanish = new[] { "Inicio", "Propiedades", "Proyectos", "Qué ofrecemos", "Contacto" };
        var navGerman = new[] { "Start", "Immobilien", "Projekte", "Was wir bieten", "Kontakt" };
        var navFrench = new[] { "Accueil", "Biens", "Projets", "Ce que nous offrons", "Contact" };
        for (var i = 0; i < nav.Count; i++)
        {
            Tr("ar", "nav", nav[i].Id.ToString(), "label", navArabic[i]);
            Tr("es", "nav", nav[i].Id.ToString(), "label", navSpanish[i]);
            Tr("de", "nav", nav[i].Id.ToString(), "label", navGerman[i]);
            Tr("fr", "nav", nav[i].Id.ToString(), "label", navFrench[i]);
        }

        Tr("ar", "page", home.Id.ToString(), "title", "إنهانس - عقارات فاخرة");
        Tr("ar", "page", home.Id.ToString(), "metaDescription", "فيلات وبنتهاوس وشقق مختارة في مصر، بصور تليق بالعقار.");
        Tr("ar", "page", offering.Id.ToString(), "title", "إحنا بنقدم إيه");
        Tr("ar", "page", offering.Id.ToString(), "metaDescription", "المنتج اللي ورا الموقع: كتالوج عقارات، خط معالجة صور، لوحة تحكم، وخمس لغات.");

        Tr("ar", "section", hero.Id.ToString(), "eyebrow", "عقارات فاخرة");
        Tr("ar", "section", hero.Id.ToString(), "title", "اختار بيت يشبه طريقة عيشك");
        Tr("ar", "section", hero.Id.ToString(), "subtitle", "كتالوج مختار من الفيلات والبنتهاوس والشقق، بأسعار متأكد منها وصور تقدر تثق فيها.");
        Tr("ar", "section", hero.Id.ToString(), "actionLabel", "اتفرج على العقارات");
        Tr("ar", "section", featured.Id.ToString(), "eyebrow", "مختار بعناية");
        Tr("ar", "section", featured.Id.ToString(), "title", "عقارات مميزة");
        Tr("ar", "section", featured.Id.ToString(), "subtitle", "اختيار الأسبوع من الكتالوج.");
        Tr("ar", "section", featured.Id.ToString(), "actionLabel", "كل العقارات");
        Tr("ar", "section", projectsSection.Id.ToString(), "eyebrow", "مشاريع");
        Tr("ar", "section", projectsSection.Id.ToString(), "title", "مشاريع بنمثلها");
        Tr("ar", "section", projectsSection.Id.ToString(), "subtitle", "مشاريع جديدة بمتاحيتها وتاريخ التسليم.");
        Tr("ar", "section", projectsSection.Id.ToString(), "actionLabel", "كل المشاريع");
        Tr("ar", "section", offeringTeaser.Id.ToString(), "eyebrow", "إحنا بنقدم إيه");
        Tr("ar", "section", offeringTeaser.Id.ToString(), "title", "منصة واحدة للعقار والصور والعملاء");
        Tr("ar", "section", offeringTeaser.Id.ToString(), "subtitle", "نفس التطبيق بيشغل الموقع ولوحة التحكم وخط الصور. مفيش حاجة مكتوبة مرتين، ومفيش حاجة متحجرة في الصفحة.");
        Tr("ar", "section", offeringTeaser.Id.ToString(), "actionLabel", "إزاي بيشتغل");
        Tr("ar", "section", stats.Id.ToString(), "title", "الكتالوج النهاردة");
        Tr("ar", "section", testimonials.Id.ToString(), "eyebrow", "عملاء");
        Tr("ar", "section", testimonials.Id.ToString(), "title", "العملاء بيقولوا إيه");
        Tr("ar", "section", cta.Id.ToString(), "title", "قوللنا بتدور على إيه");
        Tr("ar", "section", cta.Id.ToString(), "subtitle", "ابعت الطلب ومستشار يرد عليك في يوم عمل.");
        Tr("ar", "section", cta.Id.ToString(), "actionLabel", "اتكلم مع مستشار");
        Tr("ar", "section", contact.Id.ToString(), "eyebrow", "اتصل بنا");
        Tr("ar", "section", contact.Id.ToString(), "title", "ابدأ الكلام");
        Tr("ar", "section", contact.Id.ToString(), "subtitle", "سيب بياناتك وإحنا نكلمك.");
        Tr("ar", "section", offIntro.Id.ToString(), "eyebrow", "المنتج");
        Tr("ar", "section", offIntro.Id.ToString(), "title", "الموقع اللي قدامك هو المنتج");
        Tr("ar", "section", offIntro.Id.ToString(), "subtitle", "إنهانس منصة عقارات: كتالوج عام، خط معالجة صور، لوحة تحكم، وطبقة ترجمة، في تطبيق واحد.");
        Tr("ar", "section", problem.Id.ToString(), "title", "مواقع العقارات بروشور بيقدم");
        Tr("ar", "section", problem.Id.ToString(), "body", "العقارات في شيت إكسل، الصور تترفع بإيد، النسخة العربية نسخة من الإنجليزية، والطلب بيروح على إيميل محدش مسؤوله. وأي تغيير محتاج مبرمج.");
        Tr("ar", "section", solution.Id.ToString(), "title", "إحنا بنينا إيه");
        Tr("ar", "section", solution.Id.ToString(), "body", "العقارات والمشاريع كيانات حقيقية بعلاقات. الصور بتتعالج مرة واحدة لخمس مقاسات وتتخدم من تخزين خارجي. المحتوى والترجمات في الداتابيز، فالموقع بيتغير من غير نشر. واللوحة شايفة كل حاجة وبتبعت إيميل لكل الجمهور بضغطة.");
        Tr("ar", "section", offerItems.Id.ToString(), "title", "أربع حاجات شغالة من الأول للآخر");
        Tr("ar", "section", howItWorks.Id.ToString(), "title", "اللي بيشغلها");

        for (var i = 0; i < properties.Count; i++)
        {
            var p = properties[i];
            var (titleAr, descAr) = PropertyArabic(i);
            Tr("ar", "property", p.Id.ToString(), "title", titleAr);
            Tr("ar", "property", p.Id.ToString(), "description", descAr);
        }
        Tr("ar", "project", projectAurora.Id.ToString(), "name", "أورورا ريزيدنسز");
        Tr("ar", "project", projectAurora.Id.ToString(), "description", "تسعون شقة ودوبلكس حوالين حديقة مركزية في القاهرة الجديدة، بتسليم على مراحل.");
        Tr("ar", "project", projectMarina.Id.ToString(), "name", "مارينا هايتس");
        Tr("ar", "project", projectMarina.Id.ToString(), "description", "شاليهات وبنتهاوس على البحر في الساحل الشمالي بشرية خاصة ومارينا.");
        Tr("ar", "project", projectGrove.Id.ToString(), "name", "ذا جروف");
        Tr("ar", "project", projectGrove.Id.ToString(), "description", "ثمانية وعشرين فيلا مستقلة في كومباوند مسور في الشيخ زايد، تم التسليم.");

        foreach (var page in new[] { home, offering })
        foreach (var section in page.Sections)
        {
            var order = 0;
            foreach (var item in section.Items) item.SortOrder = order++;
        }

        db.Translations.AddRange(translations);
        await db.SaveChangesAsync(ct);

        // A sales desk with real work in it on a fresh database: a few enquiries routed to the seeded salesperson,
        // and viewings on the calendar at times the booking grid actually offers.
        if (!await db.Viewings.AnyAsync(ct) && await db.Properties.AnyAsync(ct))
        {
            var routed = await db.Leads.OrderBy(l => l.CreatedAt).Take(4).ToListAsync(ct);
            var steps = new[] { "Call back about the asking price", "Send the floor plans", "Confirm the viewing", "Answer the mortgage question" };
            for (var i = 0; i < routed.Count; i++)
            {
                routed[i].OwnerId = agent.Id;
                routed[i].AssignedAt = DateTimeOffset.UtcNow.AddDays(-2);
                routed[i].RoutingReason = "Advisor on the property";
                routed[i].NextStep = steps[i];
                routed[i].NextStepDueAt = DateTimeOffset.UtcNow.AddHours(i == 0 ? -6 : 24 * i);
            }
            await db.SaveChangesAsync(ct);

            var cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
            DateTimeOffset Slot(DateTime day, int hour)
            {
                var local = day.Date.AddHours(hour);
                return new DateTimeOffset(local, cairo.GetUtcOffset(local)).ToUniversalTime();
            }

            var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, cairo).Date;
            var byEmail = await db.Leads.ToDictionaryAsync(l => l.Email, l => l, ct);
            Viewing Make(Property property, DateTimeOffset startsAt, ViewingStatus status, string email, AppUser? owner, string? notes)
            {
                byEmail.TryGetValue(email, out var lead);
                return new Viewing
                {
                    PropertyId = property.Id,
                    Property = property,
                    LeadId = lead?.Id,
                    Name = lead?.Name ?? "Walk-in",
                    Email = lead?.Email ?? "walkin@example.com",
                    Phone = lead?.Phone,
                    Notes = notes,
                    StartsAt = startsAt,
                    DurationMinutes = 60,
                    Status = status,
                    OwnerId = owner?.Id,
                    DecidedAt = status == ViewingStatus.Requested ? null : DateTimeOffset.UtcNow.AddHours(-1)
                };
            }

            db.Viewings.AddRange(
                Make(properties[1], Slot(today, 12), ViewingStatus.Confirmed, "mariam.adel@example.com", agent, "Wants to see the terrace light in the afternoon."),
                Make(properties[0], Slot(today.AddDays(1), 10), ViewingStatus.Requested, "omar.fathy@example.com", agent, "Bring the price history."),
                Make(properties[3], Slot(today.AddDays(1), 15), ViewingStatus.Requested, "hana.samir@example.com", null, "Nobody has picked this one up yet."),
                Make(properties[4], Slot(today.AddDays(3), 11), ViewingStatus.Confirmed, "youssef.i@example.com", agent, "Cash buyer, wants the management contract too."));
            await db.SaveChangesAsync(ct);
        }

        var mediaPlan = new List<(Guid OwnerId, bool IsProperty, int Count)>();
        foreach (var project in new[] { projectAurora, projectMarina, projectGrove }) mediaPlan.Add((project.Id, false, 1));
        foreach (var property in properties) mediaPlan.Add((property.Id, true, 2));

        var index = 0;
        foreach (var (ownerId, isProperty, count) in mediaPlan)
        {
            for (var i = 0; i < count; i++)
            {
                var bytes = await ImagePipeline.CreatePlaceholderAsync(1600, 1000, $"{ownerId}-{i}", ct);
                await using var stream = new MemoryStream(bytes);
                await mediaService.UploadAsync(stream, $"seed-{index}.webp", "image/webp",
                    isProperty ? ownerId : null, isProperty ? null : ownerId, i == 0, ct);
                index++;
            }
        }

        logger.LogInformation("Seeded tenant {Tenant} with {Properties} properties, {Projects} projects, {Translations} translations, {Media} media",
            tenant.Slug, properties.Count, 3, translations.Count, index);
    }

    private static SiteSection Section(SitePage page, string key, SectionKind kind, string? eyebrow, string title,
        string? subtitle, string? body, string? actionLabel, string? actionUrl)
    {
        var section = new SiteSection
        {
            PageId = page.Id,
            Key = key,
            SortOrder = page.Sections.Count,
            Kind = kind,
            Eyebrow = eyebrow,
            Title = title,
            Subtitle = subtitle,
            Body = body,
            ActionLabel = actionLabel,
            ActionUrl = actionUrl
        };
        page.Sections.Add(section);
        return section;
    }

    private static Property NewProperty(string title, string description, PropertyType type, ListingStatus status, decimal price,
        int bedrooms, int bathrooms, double area, string city, string district, Project? project, AppUser agent, bool featured)
    {
        var property = new Property
        {
            Slug = Enhance.Api.Common.Slugger.Create(title, "property"),
            Title = title,
            Description = description,
            Type = type,
            Status = status,
            Price = price,
            Currency = "EGP",
            Bedrooms = bedrooms,
            Bathrooms = bathrooms,
            AreaSqm = area,
            City = city,
            District = district,
            ProjectId = project?.Id,
            AgentId = agent.Id,
            IsFeatured = featured,
            IsPublished = true
        };
        var features = new[] { "Private pool", "Smart home", "Landscaped garden", "24/7 security", "Covered parking", "Gym access" };
        var offset = Math.Abs(title.GetHashCode()) % 3;
        for (var i = 0; i < 4; i++)
            property.Features.Add(new PropertyFeature { Label = features[(i + offset) % features.Length], SortOrder = i });
        return property;
    }

    private static (string Title, string Description) PropertyArabic(int index) => index switch
    {
        0 => ("فيلا بالم هيلز", "فيلا خمس غرف بحمام سباحة خاص وحديقة منسقة وروف، على عشر دقايق من بوابة الشيخ زايد."),
        1 => ("بنتهاوس بفيو النيل", "بنتهاوس بدور كامل بتراس ستين متر على النيل، في مبنى ٢٠١٩ بأسانسيرين وبواب."),
        2 => ("تاون هاوس ميفيدا", "تاون هاوس أربع غرف بحديقة خاصة وجراج مغطى وعضوية الكلوب."),
        3 => ("دوبلكس هايد بارك", "دوبلكس تلات غرف بصالة بارتفاع دورين ومدخل خاص، جاهز للسكن."),
        4 => ("شاليه هاسيندا باي", "شاليه تلات غرف على دقيقتين من البحر، مفروش ومعاه عقد إدارة."),
        5 => ("دور مكتبي داون تاون", "دور مكتبي ٢١٠ متر في داون تاون العاصمة الإدارية، متشطب ومتاح فوراً."),
        6 => ("شقة ووتر واي", "شقة تلات غرف على كورنيش الووتر واي، بحمام سباحة وصالة جيم مشتركة."),
        _ => ("فيلا زايد ريجنسي", "فيلا أربع غرف على ناصية بحديقة من تلات جهات وغرفة خدم منفصلة.")
    };
}
