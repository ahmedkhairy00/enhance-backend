using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Media;
using Enhance.Api.Infrastructure.Configuration;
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
        var environment = sp.GetRequiredService<IHostEnvironment>();
        var isDevelopment = environment.IsDevelopment();
        var mediaService = sp.GetRequiredService<MediaService>();
        var images = sp.GetRequiredService<ImagePipeline>();

        foreach (var role in new[] { "Admin", "Manager", "Sales", "Editor", "Customer", "PlatformOwner" })
        {
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole<Guid>(role) { Id = Guid.NewGuid() });
        }

        var defaultSlug = Settings.Read(config, "Tenancy:DefaultSlug") ?? "enhance";
        // Strictly by slug, never "the first workspace that happens to exist". On a database that also holds the demo
        // workspaces, that fallback would seed the owner's content into a demo company.
        var tenant = await tenants.FindAsync(defaultSlug, ct);
        if (tenant is null)
        {
            // Active is set here rather than left to the model default: an inactive workspace answers every route with
            // the same 404 as a missing one, and that is a hard thing to see from the outside. The line says the slug
            // out loud because the one thing that makes a seeded workspace invisible is a slug the host does not
            // resolve to, and the host label and Tenancy:DefaultSlug have to agree.
            tenant = new Tenant { Slug = defaultSlug, Name = "Enhance", Plan = "standard", IsActive = true };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Created the owner's workspace with slug {Slug}. Requests must resolve to this slug: the host label or the X-Tenant header has to match it, and Tenancy:DefaultSlug should be the same.", defaultSlug);
        }
        else logger.LogInformation("Seeding the owner's workspace {Slug}", defaultSlug);
        tenantContext.Set(tenant);

        // Plans are reference data and already exist by now (ReferenceData runs before seeding). All this
        // has to do is give the demo workspace a subscription, without which its entitlements are empty.
        if (!await db.Subscriptions.AnyAsync(s => s.TenantId == tenant.Id, ct))
        {
            var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == "growth", ct)
                       ?? await db.Plans.OrderBy(p => p.SortOrder).FirstAsync(ct);
            db.Subscriptions.Add(new Subscription
            {
                TenantId = tenant.Id,
                Plan = plan,
                PlanId = plan.Id,
                Status = SubscriptionStatus.Active,
                Currency = "EGP",
                Amount = plan.PriceEgp,
                StartedAt = DateTimeOffset.UtcNow,
                CurrentPeriodStart = DateTimeOffset.UtcNow,
                CurrentPeriodEnd = DateTimeOffset.UtcNow.AddMonths(1)
            });
            await db.SaveChangesAsync(ct);
        }

        // Before the "already seeded" exit, so a database seeded before this role existed picks it up on the
        // next start instead of losing the operator's view for good.
        await EnsurePlatformOwnerAsync(users, Settings.Read(config, "Seed:AdminEmail") ?? "admin@enhance.local", logger);

        // The marker is the owner's own site content, not the language list. A demo workspace may have created the five
        // languages already, and that must not be read as "this workspace is seeded".
        if (await db.SiteSettings.AnyAsync(ct))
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
        // The code is the primary key and the languages are shared by every workspace, so only the missing ones are
        // added: a duplicate would fail the save below and stop the seed.
        var knownLanguages = await db.Languages.Select(l => l.Code).ToListAsync(ct);
        db.Languages.AddRange(languages.Where(l => !knownLanguages.Contains(l.Code)));

        var admin = new AppUser
        {
            UserName = Settings.Read(config, "Seed:AdminEmail") ?? "admin@enhance.local",
            Email = Settings.Read(config, "Seed:AdminEmail") ?? "admin@enhance.local",
            FullName = config["Seed:AdminFullName"] ?? "Admin",
            EmailConfirmed = true
        };
        // The password is never a literal and never defaulted. Outside development seeding refuses to create an
        // admin without one; inside development it mints a one-off random password and says so once in the log.
        var adminPassword = Settings.Read(config, "Seed:AdminPassword");
        if (string.IsNullOrWhiteSpace(adminPassword))
        {
            if (!isDevelopment)
                throw new InvalidOperationException(
                    "Seed:AdminPassword must be set before seeding outside Development. Refusing to create an admin account without it.");
            adminPassword = GeneratePassword();
            logger.LogWarning("Seed:AdminPassword was not set; generated a one-off admin password for this development run: {Password}", adminPassword);
        }

        var created = await users.CreateAsync(admin, adminPassword);
        if (created.Succeeded)
        {
            await users.AddToRoleAsync(admin, "Admin");
            await users.AddToRoleAsync(admin, "PlatformOwner");
        }
        else
        {
            // Everything below this line is written as the admin: properties carry the agent, projects and leads carry
            // the owner. Without that account those ids are empty and the first save fails on a foreign key, which the
            // log reports as a database error when the real problem is the password. Stop here, name what the account
            // policy wants, and leave the workspace for the next start: no site content was written, the marker is
            // still empty, and a valid password fills it.
            logger.LogError(
                "Seeding stopped before the site content: the admin account {Email} could not be created, so the content would have no owner. Identity rejected the password with: {Errors}. Set Seed:AdminPassword to at least 8 characters with at least one digit and restart. Nothing was written, and the seed runs again on the next start.",
                admin.Email, string.Join("; ", created.Errors.Select(e => e.Description)));
            return;
        }

        // Demo staff belong to the development seed and nowhere else. A production seed creates the tenant, the
        // admin account and the content, and no other account at all.
        var agent = admin;
        var manager = admin;
        if (isDevelopment)
        {
            var sara = new AppUser
            {
                UserName = "sara@enhance.local",
                Email = "sara@enhance.local",
                FullName = "Sara Mansour",
                JobTitle = "Senior property advisor",
                EmailConfirmed = true
            };
            if ((await users.CreateAsync(sara, adminPassword)).Succeeded)
            {
                await users.AddToRoleAsync(sara, "Sales");
                agent = sara;
            }

            manager = new AppUser
            {
                UserName = "omar@enhance.local",
                Email = "omar@enhance.local",
                FullName = "Omar Fahmy",
                JobTitle = "Sales manager",
                EmailConfirmed = true
            };
            if ((await users.CreateAsync(manager, adminPassword)).Succeeded)
            {
                await users.AddToRoleAsync(manager, "Manager");
            }
            else manager = admin;

            var editor = new AppUser
            {
                UserName = "mona@enhance.local",
                Email = "mona@enhance.local",
                FullName = "Mona Adel",
                JobTitle = "Content editor",
                EmailConfirmed = true
            };
            if ((await users.CreateAsync(editor, adminPassword)).Succeeded) await users.AddToRoleAsync(editor, "Editor");
        }

        var settings = new List<SiteSetting>
        {
            new() { Key = "brand.name", Value = "Enhance", Group = "brand" },
            new() { Key = "brand.tagline", Value = "Luxury property, handled properly", Group = "brand" },
            new() { Key = "brand.legalName", Value = "Enhance Real Estate", Group = "brand" },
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

        var featured = Section(home, "featured", SectionKind.FeaturedProperties, "SELECTED HOMES", "Featured|properties",
            "Hand-picked this week from the catalogue.", null, "View all properties", "/properties");

        var projectsSection = Section(home, "projects", SectionKind.Projects, "DEVELOPMENTS", "Landmark projects",
            "New developments we represent, with availability and completion dates.", null, "See all projects", "/projects");

        var offeringTeaser = Section(home, "offering-teaser", SectionKind.Offering, "WHAT WE OFFER", "One platform for property,|media and clients",
            "The same application runs the public site, the media pipeline and the admin back office. Nothing is typed twice, and nothing is hardcoded in the page.", null,
            "How it works", "/offering");
        offeringTeaser.Items.Add(new SectionItem { Title = "Property catalogue", Body = "Properties, projects, features and media with real relations, not a flat table.", Icon = "home", Value = "01" });
        offeringTeaser.Items.Add(new SectionItem { Title = "Media pipeline", Body = "Every upload is converted to WebP at five widths with a low-quality placeholder.", Icon = "image", Value = "02" });
        offeringTeaser.Items.Add(new SectionItem { Title = "Client pipeline", Body = "Enquiries land in the admin inbox with the property attached.", Icon = "users", Value = "03" });
        offeringTeaser.Items.Add(new SectionItem { Title = "Five languages", Body = "Content is translated in the database, not in the template.", Icon = "globe", Value = "04" });

        var stats = Section(home, "stats", SectionKind.Stats, null, "The catalogue today", null, null, null, null);
        var categories = Section(home, "categories", SectionKind.Categories, "BROWSE BY TYPE", "Property|Categories",
            null, null, null, null);
        stats.Items.Add(new SectionItem { Value = "8", Label = "Properties" });
        stats.Items.Add(new SectionItem { Value = "3", Label = "Projects" });
        stats.Items.Add(new SectionItem { Value = "5", Label = "Languages" });

        // The vision band: brand tone, not a factual claim. The headline is the template's own line, the paragraph
        // describes what this product actually does, and all of it is editable in the admin.
        var vision = Section(home, "vision", SectionKind.RichText, "THE VISION", "Property is not just a purchase. | It is a legacy.",
            null,
            "Every home on this page is published from the same workspace that answers the enquiry behind it: the photographs run through the media pipeline, the words are translated into five languages, and the reply lands in the admin for an advisor to pick up. Nothing you see here is a static brochure.",
            "Our philosophy", "/offering");
        var testimonials = Section(home, "testimonials", SectionKind.Testimonials, "CLIENTS", "What clients say", null, null, null, null);
        // No quotes are seeded: a client endorsement and a client's name are claims about real people that nobody
        // here can back. The block renders only the testimonials a workspace publishes.

        // The team block carries no seeded people: its cards come from the workspace's staff accounts, and the
        // reference's "full team" button has no page behind it yet, so it is not rendered.
        var team = Section(home, "team", SectionKind.Team, "THE TEAM", "Meet our|advisors", null, null, null, null);
        var cta = Section(home, "cta", SectionKind.Cta, "START YOUR JOURNEY", "Your dream property|awaits you.",
            null,
            "Tell us what you are looking for and an advisor will match it against what we have.",
            "Talk to an advisor", "/contact");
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

        var projectAurora = new Project { Slug = "aurora-residences", Name = "Aurora Residences", Description = "Ninety apartments and duplexes around a central garden in New Cairo, delivered in phases.", City = "New Cairo", District = "Fifth Settlement", Developer = "Aurora Development", CompletionDate = new DateOnly(2027, 6, 1), Status = ProjectStatus.Selling, IsFeatured = true, Latitude = 30.0285, Longitude = 31.4720 };
        var projectMarina = new Project { Slug = "marina-heights", Name = "Marina Heights", Description = "Sea-facing chalets and penthouses on the North Coast with a private beach and marina.", City = "North Coast", District = "Sidi Heneish", Developer = "Marina Group", CompletionDate = new DateOnly(2026, 8, 1), Status = ProjectStatus.Selling, IsFeatured = true, Latitude = 31.0980, Longitude = 27.6520 };
        var projectGrove = new Project { Slug = "the-grove", Name = "The Grove", Description = "Twenty-eight standalone villas on a gated site in Sheikh Zayed, completed and handed over.", City = "Sheikh Zayed", District = "Zayed 2000", Developer = "Grove Estates", CompletionDate = new DateOnly(2025, 11, 1), Status = ProjectStatus.Completed, Latitude = 30.0110, Longitude = 30.9430 };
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

        // Demo enquiries are development-only for the same reason as the demo staff: a production workspace must
        // not open with invented people in its inbox.
        var leadSeeds = !isDevelopment ? Array.Empty<(string, string, string?, string, LeadStatus, int)>() : new[]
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
            if (setting.Key == "brand.tagline") Tr("ar", "setting", setting.Key, "value", "عقارات فاخرة، بإدارة احترافية");
            if (setting.Key == "contact.address") Tr("ar", "setting", setting.Key, "value", "القاهرة الجديدة، القاهرة، مصر");
            if (setting.Key == "brand.tagline") Tr("es", "setting", setting.Key, "value", "Propiedades de lujo, bien gestionadas");
            if (setting.Key == "brand.tagline") Tr("de", "setting", setting.Key, "value", "Luxusimmobilien, richtig verwaltet");
            if (setting.Key == "brand.tagline") Tr("fr", "setting", setting.Key, "value", "Immobilier de luxe, bien géré");
        }

        var navArabic = new[] { "الرئيسية", "العقارات", "المشاريع", "ما نقدمه", "اتصل بنا" };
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
        Tr("ar", "page", offering.Id.ToString(), "title", "ما نقدمه");
        Tr("ar", "page", offering.Id.ToString(), "metaDescription", "المنتج الذي يقف خلف الموقع: كتالوج عقارات، وخط معالجة صور، ولوحة تحكم، وخمس لغات.");

        Tr("ar", "section", hero.Id.ToString(), "eyebrow", "عقارات فاخرة");
        Tr("ar", "section", hero.Id.ToString(), "title", "اختر منزلًا يشبه طريقة حياتك");
        Tr("ar", "section", hero.Id.ToString(), "subtitle", "كتالوج مختار من الفيلات والبنتهاوس والشقق، بأسعار موثوقة وصور يمكنك الوثوق بها.");
        Tr("ar", "section", hero.Id.ToString(), "actionLabel", "تصفح العقارات");
        Tr("ar", "section", featured.Id.ToString(), "eyebrow", "مختار بعناية");
        Tr("ar", "section", featured.Id.ToString(), "title", "عقارات|مميزة");
        Tr("ar", "section", categories.Id.ToString(), "title", "أنواع|العقارات");
        Tr("ar", "section", categories.Id.ToString(), "eyebrow", "تصفح حسب النوع");
        Tr("ar", "section", featured.Id.ToString(), "subtitle", "اختيار الأسبوع من الكتالوج.");
        Tr("ar", "section", featured.Id.ToString(), "actionLabel", "كل العقارات");
        Tr("ar", "section", projectsSection.Id.ToString(), "eyebrow", "مشاريع");
        Tr("ar", "section", projectsSection.Id.ToString(), "title", "مشاريع نمثلها");
        Tr("ar", "section", projectsSection.Id.ToString(), "subtitle", "مشاريع جديدة بمتاحيتها وتاريخ التسليم.");
        Tr("ar", "section", projectsSection.Id.ToString(), "actionLabel", "كل المشاريع");
        Tr("ar", "section", offeringTeaser.Id.ToString(), "eyebrow", "ما نقدمه");
        Tr("ar", "section", offeringTeaser.Id.ToString(), "title", "منصة واحدة للعقار والصور والعملاء");
        Tr("ar", "section", offeringTeaser.Id.ToString(), "subtitle", "التطبيق نفسه يشغّل الموقع ولوحة التحكم وخط الصور. لا شيء مكتوب مرتين، ولا شيء ثابت في الصفحة.");
        Tr("ar", "section", offeringTeaser.Id.ToString(), "actionLabel", "كيف يعمل");
        Tr("ar", "section", stats.Id.ToString(), "title", "الكتالوج اليوم");
        Tr("ar", "section", vision.Id.ToString(), "eyebrow", "الرؤية");
        Tr("ar", "section", vision.Id.ToString(), "title", "العقار ليس مجرد عملية شراء. | إنه إرث.");
        Tr("ar", "section", vision.Id.ToString(), "body", "كل عقار على هذه الصفحة يُنشر من المساحة نفسها التي ترد على الاستفسار عنه: الصور تمر عبر خط معالجة الوسائط، والنص يُترجم إلى خمس لغات، والرد يصل إلى لوحة التحكم ليأخذه مستشار. لا شيء هنا بروشور ثابت.");
        Tr("ar", "section", vision.Id.ToString(), "actionLabel", "فلسفتنا");
        Tr("ar", "section", testimonials.Id.ToString(), "eyebrow", "عملاء");
        Tr("ar", "section", testimonials.Id.ToString(), "title", "ماذا يقول عملاؤنا");
        Tr("ar", "section", team.Id.ToString(), "eyebrow", "الفريق");
        Tr("ar", "section", team.Id.ToString(), "title", "تعرّف على|مستشارينا");
        Tr("ar", "section", cta.Id.ToString(), "eyebrow", "ابدأ رحلتك");
        Tr("ar", "section", cta.Id.ToString(), "title", "العقار الذي تحلم به|ينتظرك.");
        Tr("ar", "section", cta.Id.ToString(), "body", "أخبرنا بما تبحث عنه وسيطابقه أحد مستشارينا بما لدينا.");
        Tr("ar", "section", cta.Id.ToString(), "actionLabel", "تحدث مع مستشار");
        Tr("ar", "section", contact.Id.ToString(), "eyebrow", "اتصل بنا");
        Tr("ar", "section", contact.Id.ToString(), "title", "ابدأ المحادثة");
        Tr("ar", "section", contact.Id.ToString(), "subtitle", "اترك بياناتك وسنتصل بك.");
        Tr("ar", "section", offIntro.Id.ToString(), "eyebrow", "المنتج");
        Tr("ar", "section", offIntro.Id.ToString(), "title", "الموقع الذي أمامك هو المنتج");
        Tr("ar", "section", offIntro.Id.ToString(), "subtitle", "إنهانس منصة عقارات: كتالوج عام، خط معالجة صور، لوحة تحكم، وطبقة ترجمة، في تطبيق واحد.");
        Tr("ar", "section", problem.Id.ToString(), "title", "مواقع العقارات كتيّبات تقدم");
        Tr("ar", "section", problem.Id.ToString(), "body", "العقارات في ملف إكسل، والصور تُرفع يدويًا، والنسخة العربية نسخة من الإنجليزية، والطلب يصل إلى بريد لا يتابعه أحد. وأي تغيير يحتاج مبرمجًا.");
        Tr("ar", "section", solution.Id.ToString(), "title", "ما بنيناه");
        Tr("ar", "section", solution.Id.ToString(), "body", "العقارات والمشاريع كيانات حقيقية بعلاقات. تُعالج الصور مرة واحدة بخمسة مقاسات وتُقدَّم من تخزين خارجي. المحتوى والترجمات في قاعدة البيانات، فيتغير الموقع دون نشر. ولوحة التحكم ترى كل شيء وترسل بريدًا إلى كل جمهور بضغطة واحدة.");
        Tr("ar", "section", offerItems.Id.ToString(), "title", "أربع وظائف تعمل من البداية إلى النهاية");
        Tr("ar", "section", howItWorks.Id.ToString(), "title", "ما يشغلها");

        for (var i = 0; i < properties.Count; i++)
        {
            var p = properties[i];
            var (titleAr, descAr) = PropertyArabic(i);
            Tr("ar", "property", p.Id.ToString(), "title", titleAr);
            Tr("ar", "property", p.Id.ToString(), "description", descAr);
        }
        Tr("ar", "project", projectAurora.Id.ToString(), "name", "أورورا ريزيدنسز");
        Tr("ar", "project", projectAurora.Id.ToString(), "description", "تسعون شقة ودوبلكس حول حديقة مركزية في القاهرة الجديدة، بتسليم على مراحل.");
        Tr("ar", "project", projectMarina.Id.ToString(), "name", "مارينا هايتس");
        Tr("ar", "project", projectMarina.Id.ToString(), "description", "شاليهات وبنتهاوس على البحر في الساحل الشمالي بشاطئ خاص ومارينا.");
        Tr("ar", "project", projectGrove.Id.ToString(), "name", "ذا جروف");
        Tr("ar", "project", projectGrove.Id.ToString(), "description", "ثمانية وعشرين فيلا مستقلة في مجمع مسور في الشيخ زايد، تم التسليم.");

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

        // The photographs are the expensive part of a seed: every one of them runs through the image pipeline and
        // writes six files to storage. That is also the part most likely to fail on a small host, between a folder the
        // application cannot write to and a memory budget it cannot meet, so it can be switched off and a failure is a
        // warning instead of a dead site. A property without a photograph still renders: the site falls back to its
        // bundled pictures.
        var mediaPlan = new List<(Guid OwnerId, bool IsProperty, int Count)>();
        foreach (var project in new[] { projectAurora, projectMarina, projectGrove }) mediaPlan.Add((project.Id, false, 1));
        foreach (var property in properties) mediaPlan.Add((property.Id, true, 2));

        var index = 0;
        if (config.GetValue<bool?>("Seed:Media") ?? true)
        {
            foreach (var (ownerId, isProperty, count) in mediaPlan)
            {
                for (var i = 0; i < count; i++)
                {
                    try
                    {
                        var photo = SeedPhoto(isProperty, index);
                        await using var stream = new MemoryStream(photo);
                        await mediaService.UploadAsync(stream, $"seed-{index}.jpg", "image/jpeg",
                            isProperty ? ownerId : null, isProperty ? null : ownerId, i == 0, ct);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Seed photograph {Index} could not be stored; the record keeps no image", index);
                    }
                    index++;
                }
            }
        }
        else
        {
            logger.LogInformation("Seed:Media is off, so the seeded catalogue carries no photographs");
        }

        logger.LogInformation("Seeded tenant {Tenant} with {Properties} properties, {Projects} projects, {Translations} translations, {Media} media",
            tenant.Slug, properties.Count, 3, translations.Count, index);
    }

    /// <summary>
    /// A photograph from the bundled demo set, so a seeded catalogue looks like a real one. The same record always
    /// gets the same picture, and every file goes through the normal media pipeline, variants and all.
    /// </summary>
    private static byte[] SeedPhoto(bool isProperty, int index)
    {
        var name = isProperty ? $"property-{index % 5 + 1}.jpg" : $"hero-{index % 3 + 1}.jpg";
        var assembly = typeof(SeedData).Assembly;
        var resource = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(name, StringComparison.Ordinal));
        if (resource is null)
            throw new InvalidOperationException($"Seed photograph {name} is not embedded in the assembly.");
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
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
            IsPublished = true,
            Latitude = CityCentre(city, title, 0),
            Longitude = CityCentre(city, title, 1)
        };
        var features = new[] { "Private pool", "Smart home", "Landscaped garden", "24/7 security", "Covered parking", "Gym access" };
        var offset = Math.Abs(title.GetHashCode()) % 3;
        for (var i = 0; i < 4; i++)
            property.Features.Add(new PropertyFeature { Label = features[(i + offset) % features.Length], SortOrder = i });
        return property;
    }

    /// <summary>
    /// A demo listing has no surveyed address, so it sits a few hundred metres from its district centre. The
    /// offset is derived from the title, which keeps it stable between runs and inside the right district.
    /// </summary>
    private static double? CityCentre(string city, string title, int axis)
    {
        var centre = city.Trim().ToLowerInvariant() switch
        {
            "new cairo" => (30.0285, 31.4720),
            "north coast" => (31.0980, 27.6520),
            "sheikh zayed" => (30.0110, 30.9430),
            "6th of october" => (29.9697, 30.9445),
            "cairo" => (30.0444, 31.2357),
            "giza" => (30.0131, 31.2089),
            "alexandria" => (31.2001, 29.9187),
            "ain sokhna" => (29.6000, 32.3300),
            "new capital" => (30.0100, 31.7500),
            _ => (0d, 0d)
        };
        if (centre.Item1 == 0) return null;
        var seed = Math.Abs(title.GetHashCode() % 40) / 1000.0 + 0.004;
        return axis == 0 ? Math.Round(centre.Item1 + seed, 5) : Math.Round(centre.Item2 - seed / 2, 5);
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

    /// <summary>
    /// The account that runs the platform is the only one that sees every workspace. A workspace created by
    /// signup gets Admin inside its own tenant and nothing else, so this role is never handed out by signup.
    /// </summary>
    /// <summary>A one-off password for a development seed that did not supply one. Never logged outside that path.</summary>
    private static string GeneratePassword()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%";
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(20);
        var chars = bytes.Select(b => alphabet[b % alphabet.Length]).ToArray();
        return new string(chars) + "aA1!";
    }

    private static async Task EnsurePlatformOwnerAsync(UserManager<AppUser> users, string email, ILogger logger)
    {
        var owner = await users.FindByEmailAsync(email);
        if (owner is null) return;
        if (!await users.IsInRoleAsync(owner, "PlatformOwner"))
        {
            var result = await users.AddToRoleAsync(owner, "PlatformOwner");
            if (!result.Succeeded)
                logger.LogWarning("Platform owner grant failed: {Errors}", string.Join("; ", result.Errors.Select(e => e.Description)));
        }
    }
}
