using Enhance.Api.Domain;

namespace Enhance.Api.Data;

/// <summary>
/// The words on the two pages that belong to the platform's own workspace rather than to a customer: the landing
/// page and the page the menu calls "What we offer".
///
/// They are here, in one table, for two reasons. The seeder writes them when the database is first built, and the
/// revision pass in <see cref="Features.Tenancy.LandingCopyRevision"/> rewrites the same words in a database that
/// was built before they were rewritten. Both read this table, so a change to the copy cannot reach a new database
/// and miss an old one, or the other way round.
///
/// Two rules hold for every line here, and they are the reason the table is worth reading before it is edited:
///
/// <list type="bullet">
/// <item>the landing page sells the product to a brokerage, and the offering page speaks to that brokerage's own
/// customer. Neither describes how the software is built: no frameworks, no database, no pipeline, no hosting.</item>
/// <item>a page may only promise what the product does today. There is no reservations desk, no offers, no
/// contracts, no commission and no rentals, so no line here mentions one, and none is written as "coming soon".</item>
/// </list>
///
/// <see cref="Line.Old"/> and <see cref="ItemLine.Old"/> are the words the seed wrote before this revision. They are
/// the match the revision pass looks for, which is how it tells a page nobody has touched from a page whose owner
/// has written their own text and must be left alone. Never edit an Old value: it stops being a match.
/// </summary>
public static class LandingCopy
{
    /// <summary>One field of a page or of a section. <c>Section</c> is empty for a field on the page itself.</summary>
    public sealed record Line(string Page, string Section, string Field, string Old, string En, string Ar, string Es, string Fr, string De);

    /// <summary>One field of the nth item inside a section, counted in the order the seed added them.</summary>
    public sealed record ItemLine(string Page, string Section, int Index, string Field, string Old, string En, string Ar, string Es, string Fr, string De);

    /// <summary>
    /// The second button on the landing hero. The hero keeps it inside the section's settings, so this is the one
    /// piece of copy on these pages that is not a column of its own.
    /// </summary>
    public static readonly (string Language, string Label)[] HeroSecondary =
    {
        ("en", "Talk to us"),
        ("ar", "تحدث إلينا"),
        ("es", "Hable con nosotros"),
        ("fr", "Parlez-nous"),
        ("de", "Sprechen Sie mit uns")
    };

    public const string HeroSecondaryUrl = "/contact";

    /// <summary>The hero settings for a landing whose second button says what it does.</summary>
    public static string HeroSecondaryJson() => System.Text.Json.JsonSerializer.Serialize(
        new { secondaryLabel = HeroSecondary[0].Label, secondaryUrl = HeroSecondaryUrl });

    /// <summary>Every language the product ships apart from the default one, which lives in the entity's own column.</summary>
    public static readonly string[] Languages = { "ar", "es", "fr", "de" };

    public static readonly Line[] Lines =
    {
        // ---------------------------------------------------------------- the landing page
        new("home", "", "title",
            "Enhance - Luxury real estate",
            "Enhance - for real estate brokerages in Egypt and the Gulf",
            "إنهانس - لشركات الوساطة العقارية في مصر والخليج",
            "Enhance - para agencias inmobiliarias en Egipto y el Golfo",
            "Enhance - pour les agences immobilières en Égypte et dans le Golfe",
            "Enhance - für Immobilienmakler in Ägypten und am Golf"),
        new("home", "", "metaDescription",
            "Curated villas, penthouses and apartments across Egypt, with media that does the property justice.",
            "A website, a catalogue, enquiries that reach a named advisor, viewings booked online and reports, for real estate brokerages in Egypt and the Gulf.",
            "موقع إلكتروني وكتالوج وحدات واستفسارات تصل إلى مستشار بالاسم ومعاينات تُحجز إلكترونيًا وتقارير، لشركات الوساطة العقارية في مصر والخليج.",
            "Una web, un catálogo, consultas que llegan a un asesor con nombre, visitas reservadas en línea e informes, para agencias inmobiliarias en Egipto y el Golfo.",
            "Un site, un catalogue, des demandes qui arrivent à un conseiller nommé, des visites réservées en ligne et des rapports, pour les agences immobilières en Égypte et dans le Golfe.",
            "Eine Website, ein Katalog, Anfragen bei einem namentlich genannten Berater, online gebuchte Besichtigungen und Berichte, für Immobilienmakler in Ägypten und am Golf."),

        new("home", "hero", "eyebrow",
            "LUXURY REAL ESTATE",
            "FOR REAL ESTATE BROKERAGES",
            "لشركات الوساطة العقارية",
            "PARA AGENCIAS INMOBILIARIAS",
            "POUR LES AGENCES IMMOBILIÈRES",
            "FÜR IMMOBILIENMAKLER"),
        new("home", "hero", "title",
            "Find a home that matches the way you live",
            "Your website,|your listings|and your team.",
            "موقعك،|ووحداتك،|وفريقك.",
            "Tu web,|tus propiedades|y tu equipo.",
            "Votre site,|vos biens|et votre équipe.",
            "Ihre Website,|Ihre Objekte|und Ihr Team."),
        new("home", "hero", "subtitle",
            "A curated catalogue of villas, penthouses and apartments, with verified pricing and media you can trust.",
            "One workspace for brokerages in Egypt and the Gulf: publish listings and projects, answer every enquiry, book viewings, and follow the work in reports, in five languages with Arabic right to left.",
            "مساحة عمل واحدة لشركات الوساطة في مصر والخليج: انشر الوحدات والمشاريع، ورد على كل استفسار، واحجز المعاينات، وتابع العمل في التقارير، بخمس لغات والعربية من اليمين إلى اليسار.",
            "Un solo espacio de trabajo para agencias en Egipto y el Golfo: publique propiedades y proyectos, responda a cada consulta, reserve visitas y siga el trabajo en informes, en cinco idiomas con el árabe de derecha a izquierda.",
            "Un seul espace de travail pour les agences en Égypte et dans le Golfe : publiez vos biens et vos projets, répondez à chaque demande, planifiez les visites et suivez le travail dans des rapports, en cinq langues dont l'arabe de droite à gauche.",
            "Ein Arbeitsbereich für Makler in Ägypten und am Golf: Objekte und Projekte veröffentlichen, jede Anfrage beantworten, Besichtigungen buchen und die Arbeit in Berichten verfolgen, in fünf Sprachen mit Arabisch von rechts nach links."),
        new("home", "hero", "actionLabel",
            "Browse properties",
            "See what you get",
            "ما تحصل عليه",
            "Ver lo que incluye",
            "Voir ce que vous obtenez",
            "Was Sie bekommen"),

        new("home", "offering-teaser", "eyebrow",
            "WHAT WE OFFER",
            "WHAT YOU GET",
            "ما تحصل عليه",
            "LO QUE INCLUYE",
            "CE QUE VOUS OBTENEZ",
            "WAS SIE BEKOMMEN"),
        new("home", "offering-teaser", "title",
            "One platform for property,|media and clients",
            "The website, the catalogue|and the desk behind them",
            "الموقع والكتالوج|والمكتب الذي يديرهما",
            "La web, el catálogo|y el despacho detrás",
            "Le site, le catalogue|et le bureau derrière",
            "Die Website, der Katalog|und das Büro dahinter"),
        new("home", "offering-teaser", "subtitle",
            "The same application runs the public site, the media pipeline and the admin back office. Nothing is typed twice, and nothing is hardcoded in the page.",
            "One workspace runs your public site and the work behind it: the listings, the enquiries and the team that answers them.",
            "مساحة عمل واحدة تدير موقعك العام والعمل الذي خلفه: الوحدات والاستفسارات والفريق الذي يرد عليها.",
            "Un solo espacio de trabajo gestiona su web pública y el trabajo que hay detrás: las propiedades, las consultas y el equipo que responde.",
            "Un seul espace de travail gère votre site public et le travail qui le fait vivre : les biens, les demandes et l'équipe qui y répond.",
            "Ein Arbeitsbereich führt Ihre öffentliche Website und die Arbeit dahinter: die Objekte, die Anfragen und das Team, das sie beantwortet."),
        new("home", "offering-teaser", "actionLabel",
            "How it works",
            "See what we offer",
            "ما نقدمه",
            "Qué ofrecemos",
            "Ce que nous offrons",
            "Was wir bieten"),

        new("home", "vision", "eyebrow",
            "THE VISION",
            "THE MARKET",
            "السوق",
            "EL MERCADO",
            "LE MARCHÉ",
            "DER MARKT"),
        new("home", "vision", "title",
            "Property is not just a purchase. | It is a legacy.",
            "Built for brokerages|in Egypt and the Gulf",
            "مصمم لشركات الوساطة|في مصر والخليج",
            "Hecho para agencias|en Egipto y el Golfo",
            "Conçu pour les agences|en Égypte et dans le Golfe",
            "Gebaut für Makler|in Ägypten und am Golf"),
        new("home", "vision", "body",
            "Every home on this page is published from the same workspace that answers the enquiry behind it: the photographs run through the media pipeline, the words are translated into five languages, and the reply lands in the admin for an advisor to pick up. Nothing you see here is a static brochure.",
            "Arabic right to left, the districts your buyers ask for by name, and prices in the currency you quote. Visitors read the site in their language, and your team works in the same place it is published from.",
            "العربية من اليمين إلى اليسار، والمناطق التي يسأل عنها عملاؤك بأسمائها، والأسعار بالعملة التي تعمل بها. يقرأ الزائر الموقع بلغته، ويعمل فريقك في المكان نفسه الذي يُنشر منه الموقع.",
            "Árabe de derecha a izquierda, los barrios que sus clientes piden por su nombre y los precios en la moneda con la que trabaja. El visitante lee la web en su idioma y su equipo trabaja donde se publica.",
            "L'arabe de droite à gauche, les quartiers que vos clients demandent par leur nom et les prix dans la devise que vous pratiquez. Le visiteur lit le site dans sa langue et votre équipe travaille là où le site est publié.",
            "Arabisch von rechts nach links, die Viertel, nach denen Ihre Kunden fragen, und Preise in der Währung, in der Sie arbeiten. Besucher lesen die Website in ihrer Sprache, und Ihr Team arbeitet dort, wo sie veröffentlicht wird."),
        new("home", "vision", "actionLabel",
            "Our philosophy",
            "What we offer",
            "ما نقدمه",
            "Qué ofrecemos",
            "Ce que nous offrons",
            "Was wir bieten"),

        new("home", "cta", "eyebrow",
            "START YOUR JOURNEY",
            "START HERE",
            "ابدأ هنا",
            "EMPIEZA AQUÍ",
            "COMMENCEZ ICI",
            "HIER BEGINNEN"),
        new("home", "cta", "title",
            "Your dream property|awaits you.",
            "Open a workspace|and publish your first listing.",
            "افتح مساحة عمل|وانشر أول وحدة.",
            "Abra un espacio|y publique su primera propiedad.",
            "Ouvrez un espace|et publiez votre premier bien.",
            "Eröffnen Sie einen Arbeitsbereich|und veröffentlichen Sie Ihr erstes Objekt."),
        new("home", "cta", "body",
            "Tell us what you are looking for and an advisor will match it against what we have.",
            "Your site, your listings and your team in one place, with every word edited in the back office.",
            "موقعك ووحداتك وفريقك في مكان واحد، وكل كلمة تُعدَّل من لوحة التحكم.",
            "Su web, sus propiedades y su equipo en un solo lugar, con cada palabra editada desde el panel.",
            "Votre site, vos biens et votre équipe au même endroit, chaque mot modifié depuis le back-office.",
            "Ihre Website, Ihre Objekte und Ihr Team an einem Ort, jedes Wort im Backoffice bearbeitet."),
        new("home", "cta", "actionLabel",
            "Talk to an advisor",
            "Start your workspace",
            "ابدأ مساحة عملك",
            "Crear mi espacio",
            "Créer mon espace",
            "Arbeitsbereich anlegen"),
        new("home", "cta", "actionUrl",
            "/contact",
            "/signup",
            "/signup",
            "/signup",
            "/signup",
            "/signup"),

        // The blocks this revision does not rewrite keep their English words and gain the languages they never had,
        // so no page on the platform's own site falls back to English when a visitor picks one.
        new("home", "featured", "eyebrow", "SELECTED HOMES", "SELECTED HOMES", "مختار بعناية", "CASAS SELECCIONADAS", "BIENS SÉLECTIONNÉS", "AUSGEWÄHLTE OBJEKTE"),
        new("home", "featured", "title", "Featured|properties", "Featured|properties", "عقارات|مميزة", "Propiedades|destacadas", "Biens|en vedette", "Ausgewählte|Objekte"),
        new("home", "featured", "subtitle", "Hand-picked this week from the catalogue.", "Hand-picked this week from the catalogue.", "اختيار الأسبوع من الكتالوج.", "Elegidas esta semana del catálogo.", "Sélectionnés cette semaine dans le catalogue.", "Diese Woche aus dem Katalog ausgewählt."),
        new("home", "featured", "actionLabel", "View all properties", "View all properties", "كل العقارات", "Ver todas las propiedades", "Voir tous les biens", "Alle Objekte ansehen"),
        new("home", "projects", "eyebrow", "DEVELOPMENTS", "DEVELOPMENTS", "مشاريع", "PROYECTOS", "PROGRAMMES", "PROJEKTE"),
        new("home", "projects", "title", "Landmark projects", "Landmark projects", "مشاريع نمثلها", "Proyectos destacados", "Programmes majeurs", "Bedeutende Projekte"),
        new("home", "projects", "subtitle", "New developments we represent, with availability and completion dates.", "New developments we represent, with availability and completion dates.", "مشاريع جديدة بمتاحيتها وتاريخ التسليم.", "Proyectos nuevos que representamos, con disponibilidad y fecha de entrega.", "Des programmes neufs que nous représentons, avec disponibilité et date de livraison.", "Neue Projekte, die wir vertreten, mit Verfügbarkeit und Fertigstellungsdatum."),
        new("home", "projects", "actionLabel", "See all projects", "See all projects", "كل المشاريع", "Ver todos los proyectos", "Voir tous les projets", "Alle Projekte ansehen"),
        new("home", "categories", "eyebrow", "BROWSE BY TYPE", "BROWSE BY TYPE", "تصفح حسب النوع", "BUSCAR POR TIPO", "PAR TYPE", "NACH TYP"),
        new("home", "categories", "title", "Property|Categories", "Property|Categories", "أنواع|العقارات", "Tipos de|propiedad", "Catégories de|biens", "Objekt|kategorien"),
        new("home", "testimonials", "eyebrow", "CLIENTS", "CLIENTS", "عملاء", "CLIENTES", "CLIENTS", "KUNDEN"),
        new("home", "testimonials", "title", "What clients say", "What clients say", "ماذا يقول عملاؤنا", "Lo que dicen los clientes", "Ce que disent nos clients", "Was Kunden sagen"),
        new("home", "team", "eyebrow", "THE TEAM", "THE TEAM", "الفريق", "EL EQUIPO", "L'ÉQUIPE", "DAS TEAM"),
        new("home", "team", "title", "Meet our|advisors", "Meet our|advisors", "تعرّف على|مستشارينا", "Conozca a|nuestros asesores", "Rencontrez|nos conseillers", "Lernen Sie unsere|Berater kennen"),
        new("home", "contact", "eyebrow", "CONTACT", "CONTACT", "اتصل بنا", "CONTACTO", "CONTACT", "KONTAKT"),
        new("home", "contact", "title", "Start a conversation", "Start a conversation", "ابدأ المحادثة", "Empiece una conversación", "Commencer une conversation", "Ein Gespräch beginnen"),
        new("home", "contact", "subtitle", "Leave your details and we will call you back.", "Leave your details and we will call you back.", "اترك بياناتك وسنتصل بك.", "Deje sus datos y le llamaremos.", "Laissez vos coordonnées et nous vous rappelons.", "Hinterlassen Sie Ihre Daten, und wir rufen Sie zurück."),

        // The figures band keeps its English words and gains the four languages it never had: the labels sat in
        // English on an Arabic page, and a band of numbers is not a reason to leave them there.
        new("home", "stats", "title",
            "The catalogue today", "The catalogue today",
            "الكتالوج اليوم", "El catálogo hoy", "Le catalogue aujourd'hui", "Der Katalog heute"),

        // ---------------------------------------------------------------- what we offer
        // The page's own title was never translated: the seeder wrote "What we offer" into the Title column and only
        // an older Arabic row existed, so Spanish, French and German showed the English title on the page itself.
        new("offering", "", "title",
            "What we offer", "What we offer",
            "ما نقدمه", "Lo que ofrecemos", "Ce que nous proposons", "Was wir bieten"),

        new("offering", "", "metaDescription",
            "The product behind the site: property catalogue, media pipeline, client pipeline and multi-language content.",
            "What we offer our clients: a catalogue you can search, projects with their delivery dates, a viewing you can book, and one named advisor who answers.",
            "ما نقدمه لعملائنا: كتالوج يمكن البحث فيه، ومشاريع بمواعيد تسليمها، ومعاينة يمكن حجزها، ومستشار واحد بالاسم يرد عليك.",
            "Lo que ofrecemos a nuestros clientes: un catálogo que puede buscar, proyectos con sus fechas de entrega, una visita que puede reservar y un asesor con nombre que responde.",
            "Ce que nous offrons à nos clients : un catalogue que vous pouvez interroger, des projets avec leurs dates de livraison, une visite que vous pouvez réserver et un conseiller nommé qui répond.",
            "Was wir unseren Kunden bieten: ein Katalog zum Durchsuchen, Projekte mit Fertigstellungsdaten, eine Besichtigung, die Sie buchen können, und ein namentlich genannter Berater, der antwortet."),

        new("offering", "intro", "eyebrow",
            "THE PRODUCT",
            "WHAT WE OFFER",
            "ما نقدمه",
            "QUÉ OFRECEMOS",
            "CE QUE NOUS OFFRONS",
            "WAS WIR BIETEN"),
        new("offering", "intro", "title",
            "The site you are looking at is the product",
            "A home you can check, and an advisor who answers",
            "وحدة يمكنك التحقق منها، ومستشار يرد عليك",
            "Una propiedad que puede comprobar, y un asesor que responde",
            "Un bien que vous pouvez vérifier, et un conseiller qui répond",
            "Ein Objekt, das Sie prüfen können, und ein Berater, der antwortet"),
        new("offering", "intro", "subtitle",
            "Enhance is a property platform: a public catalogue, a media pipeline, an admin back office and a translation layer, all in one application.",
            "We publish the homes and projects we represent with their photographs, specifications and status, and every enquiry reaches one named advisor.",
            "ننشر الوحدات والمشاريع التي نمثلها بصورها ومواصفاتها وحالتها، وكل استفسار يصل إلى مستشار محدد بالاسم.",
            "Publicamos las propiedades y los proyectos que representamos con sus fotos, sus datos y su estado, y cada consulta llega a un asesor con nombre.",
            "Nous publions les biens et les projets que nous représentons avec leurs photos, leurs caractéristiques et leur statut, et chaque demande arrive à un conseiller nommé.",
            "Wir veröffentlichen die Objekte und Projekte, die wir vertreten, mit Fotos, Ausstattung und Status, und jede Anfrage erreicht einen namentlich genannten Berater."),
        new("offering", "intro", "actionLabel",
            "See the catalogue",
            "Browse properties",
            "تصفح العقارات",
            "Ver propiedades",
            "Voir les biens",
            "Objekte ansehen"),

        new("offering", "problem", "eyebrow",
            "THE PROBLEM",
            "THE START",
            "البداية",
            "EL PRINCIPIO",
            "LE DÉPART",
            "DER ANFANG"),
        new("offering", "problem", "title",
            "Property sites are brochures that go stale",
            "Looking for a home should not mean twenty phone calls",
            "البحث عن وحدة لا ينبغي أن يعني عشرين مكالمة",
            "Buscar casa no debería significar veinte llamadas",
            "Chercher un logement ne devrait pas coûter vingt appels",
            "Wohnungssuche sollte nicht zwanzig Anrufe kosten"),
        new("offering", "problem", "body",
            "Listings live in a spreadsheet, photos are re-uploaded by hand, the Arabic version is a copy of the English one, and the enquiry lands in an inbox nobody owns. Every change needs a developer.",
            "A photograph with no address. A price that changed last month. A number nobody answers, and a home that was sold before you called. Most of the work of buying is finding out what is actually true.",
            "صورة بلا عنوان، وسعر تغيّر الشهر الماضي، ورقم لا يجيب أحد عليه، ووحدة بيعت قبل أن تتصل. معظم جهد الشراء يذهب إلى معرفة ما هو صحيح.",
            "Una foto sin dirección. Un precio que cambió el mes pasado. Un número que nadie contesta y una propiedad vendida antes de su llamada. Casi todo el esfuerzo de comprar está en averiguar qué es cierto.",
            "Une photo sans adresse. Un prix qui a changé le mois dernier. Un numéro qui ne répond pas, et un bien vendu avant votre appel. L'essentiel du travail d'achat consiste à savoir ce qui est vrai.",
            "Ein Foto ohne Adresse. Ein Preis, der sich letzten Monat geändert hat. Eine Nummer, die niemand abnimmt, und ein Objekt, das vor Ihrem Anruf verkauft wurde. Der größte Teil der Arbeit beim Kaufen besteht darin, herauszufinden, was stimmt."),

        new("offering", "solution", "eyebrow",
            "WHAT WE BUILT",
            "HOW WE WORK",
            "كيف نعمل",
            "CÓMO TRABAJAMOS",
            "NOTRE MÉTHODE",
            "SO ARBEITEN WIR"),
        new("offering", "solution", "title",
            "One data model, one pipeline, one admin",
            "One catalogue, one advisor, from the first call to the viewing",
            "كتالوج واحد ومستشار واحد، من أول مكالمة إلى المعاينة",
            "Un catálogo, un asesor, de la primera llamada a la visita",
            "Un catalogue, un conseiller, du premier appel à la visite",
            "Ein Katalog, ein Berater, vom ersten Anruf bis zur Besichtigung"),
        new("offering", "solution", "body",
            "Properties and projects are real entities with relations. Media is processed once into five widths and served from object storage. Content and translations live in the database, so the site changes without a deploy. The admin sees every record and can email the whole audience in one action.",
            "Every home we represent is on this site with its gallery, its specifications and its status. Your enquiry goes to one named advisor with a date to follow up. When you want to see a home, you pick a free time and it goes on that advisor's calendar.",
            "كل وحدة نمثلها موجودة على هذا الموقع بمعرض صورها ومواصفاتها وحالتها. واستفسارك يصل إلى مستشار محدد بالاسم مع موعد للمتابعة. وإذا أردت معاينة، تختار وقتًا متاحًا فيُضاف إلى تقويم ذلك المستشار.",
            "Cada propiedad que representamos está en este sitio con su galería, sus datos y su estado. Su consulta llega a un asesor con nombre y con una fecha de seguimiento. Cuando quiera ver una propiedad, elige una hora libre y queda en el calendario de ese asesor.",
            "Chaque bien que nous représentons figure sur ce site avec sa galerie, ses caractéristiques et son statut. Votre demande arrive à un conseiller nommé avec une date de relance. Si vous voulez visiter, vous choisissez un créneau libre et il est ajouté au calendrier de ce conseiller.",
            "Jedes Objekt, das wir vertreten, steht auf dieser Website mit Galerie, Ausstattung und Status. Ihre Anfrage geht an einen namentlich genannten Berater mit einem Termin zur Nachverfolgung. Wenn Sie ein Objekt sehen möchten, wählen Sie eine freie Zeit, und sie landet im Kalender dieses Beraters."),

        new("offering", "what-you-get", "eyebrow",
            "WHAT YOU GET",
            "WHAT YOU GET",
            "ما تحصل عليه",
            "LO QUE OBTIENE",
            "CE QUE VOUS OBTENEZ",
            "WAS SIE BEKOMMEN"),
        new("offering", "what-you-get", "title",
            "Four things, working end to end",
            "Four things, from the search to the viewing",
            "أربعة أمور، من البحث إلى المعاينة",
            "Cuatro cosas, de la búsqueda a la visita",
            "Quatre choses, de la recherche à la visite",
            "Vier Dinge, von der Suche bis zur Besichtigung"),

        new("offering", "how-it-works", "eyebrow",
            "UNDER THE HOOD",
            "AT A GLANCE",
            "باختصار",
            "EN RESUMEN",
            "EN BREF",
            "AUF EINEN BLICK"),
        new("offering", "how-it-works", "title",
            "What runs it",
            "What that means for you",
            "ماذا يعني ذلك لك",
            "Qué significa para usted",
            "Ce que cela signifie pour vous",
            "Was das für Sie bedeutet"),

        new("offering", "cta", "title",
            "Want this for your company?",
            "Tell us what you are looking for",
            "أخبرنا بما تبحث عنه",
            "Díganos qué está buscando",
            "Dites-nous ce que vous cherchez",
            "Sagen Sie uns, was Sie suchen"),
        new("offering", "cta", "subtitle",
            "It can run as your site, on your domain, in your language.",
            "Send an enquiry and the advisor who knows the area will call you.",
            "أرسل استفسارك وسيتصل بك المستشار الذي يعرف المنطقة.",
            "Envíe su consulta y le llamará el asesor que conoce la zona.",
            "Envoyez votre demande et le conseiller qui connaît le quartier vous appellera.",
            "Senden Sie Ihre Anfrage, und der Berater, der das Viertel kennt, ruft Sie an."),
        new("offering", "cta", "actionLabel",
            "Talk to us",
            "Talk to an advisor",
            "تحدث مع مستشار",
            "Hablar con un asesor",
            "Parler à un conseiller",
            "Mit einem Berater sprechen")
    };

    public static readonly ItemLine[] Items =
    {
        // ---------------------------------------------------------------- the landing page teaser
        new("home", "offering-teaser", 0, "title",
            "Property catalogue", "Your own website", "موقعك الخاص", "Su propia web", "Votre propre site", "Ihre eigene Website"),
        new("home", "offering-teaser", 0, "body",
            "Properties, projects, features and media with real relations, not a flat table.",
            "Home, properties, projects, unit pages, what we offer and contact, with every word and photograph edited in the back office.",
            "الصفحة الرئيسية والعقارات والمشاريع وصفحات الوحدات وما نقدمه واتصل بنا، وكل كلمة وصورة تُعدَّل من لوحة التحكم.",
            "Inicio, propiedades, proyectos, páginas de unidad, qué ofrecemos y contacto, con cada palabra y cada foto editadas desde el panel.",
            "Accueil, biens, projets, pages de bien, ce que nous offrons et contact, chaque mot et chaque photo modifiés depuis le back-office.",
            "Startseite, Objekte, Projekte, Objektseiten, Was wir bieten und Kontakt, jedes Wort und jedes Foto im Backoffice bearbeitet."),
        new("home", "offering-teaser", 1, "title",
            "Media pipeline", "Listings and projects", "الوحدات والمشاريع", "Propiedades y proyectos", "Biens et projets", "Objekte und Projekte"),
        new("home", "offering-teaser", 1, "body",
            "Every upload is converted to WebP at five widths with a low-quality placeholder.",
            "Search and filters on location, type, status, price and bedrooms, and a page for every home with its gallery and specifications.",
            "بحث وفلاتر حسب الموقع والنوع والحالة والسعر وعدد الغرف، وصفحة لكل وحدة بمعرض صورها ومواصفاتها.",
            "Búsqueda y filtros por ubicación, tipo, estado, precio y habitaciones, y una página para cada propiedad con su galería y sus datos.",
            "Recherche et filtres par emplacement, type, statut, prix et chambres, et une page pour chaque bien avec sa galerie et ses caractéristiques.",
            "Suche und Filter nach Lage, Typ, Status, Preis und Zimmern, und eine Seite für jedes Objekt mit Galerie und Ausstattung."),
        new("home", "offering-teaser", 2, "title",
            "Client pipeline", "Enquiries that reach a person", "استفسارات تصل إلى شخص", "Consultas que llegan a una persona", "Des demandes qui arrivent à une personne", "Anfragen, die bei einem Menschen landen"),
        new("home", "offering-teaser", 2, "body",
            "Enquiries land in the admin inbox with the property attached.",
            "Every enquiry goes to one named advisor by a stated rule, with the reason recorded and a follow-up date.",
            "كل استفسار يذهب إلى مستشار محدد بالاسم وفق قاعدة معلنة، مع تسجيل السبب وموعد للمتابعة.",
            "Cada consulta va a un asesor con nombre por una regla declarada, con el motivo registrado y una fecha de seguimiento.",
            "Chaque demande va à un conseiller nommé selon une règle annoncée, avec le motif enregistré et une date de relance.",
            "Jede Anfrage geht nach einer festgelegten Regel an einen namentlich genannten Berater, mit dokumentiertem Grund und einem Termin zur Nachverfolgung."),
        new("home", "offering-teaser", 3, "title",
            "Five languages", "Five languages", "خمس لغات", "Cinco idiomas", "Cinq langues", "Fünf Sprachen"),
        new("home", "offering-teaser", 3, "body",
            "Content is translated in the database, not in the template.",
            "Arabic right to left, English, Spanish, German and French, with a report of the fields still missing in each.",
            "العربية من اليمين إلى اليسار، والإنجليزية والإسبانية والألمانية والفرنسية، مع تقرير بالحقول الناقصة في كل لغة.",
            "Árabe de derecha a izquierda, inglés, español, alemán y francés, con un informe de los campos que faltan en cada uno.",
            "Arabe de droite à gauche, anglais, espagnol, allemand et français, avec un rapport des champs encore manquants dans chaque langue.",
            "Arabisch von rechts nach links, Englisch, Spanisch, Deutsch und Französisch, mit einem Bericht über die noch fehlenden Felder je Sprache."),

        // The landing hero's three captions. The page never prints them, but a translator opens the back office and
        // finds them, so they carry the four languages like every other field on the page.
        new("home", "hero", 0, "title", "Verified listings", "Verified listings", "وحدات موثقة", "Propiedades verificadas", "Biens vérifiés", "Geprüfte Objekte"),
        new("home", "hero", 0, "body", "Every property is inspected before it is published.", "Every property is inspected before it is published.", "كل وحدة تُفحص قبل نشرها.", "Cada propiedad se revisa antes de publicarse.", "Chaque bien est vérifié avant sa publication.", "Jedes Objekt wird vor der Veröffentlichung geprüft."),
        new("home", "hero", 1, "title", "Direct advisors", "Direct advisors", "مستشارون مباشرون", "Asesores directos", "Conseillers directs", "Direkte Berater"),
        new("home", "hero", 1, "body", "You talk to the advisor who knows the building.", "You talk to the advisor who knows the building.", "تتحدث إلى المستشار الذي يعرف المبنى.", "Habla con el asesor que conoce el edificio.", "Vous parlez au conseiller qui connaît l'immeuble.", "Sie sprechen mit dem Berater, der das Gebäude kennt."),
        new("home", "hero", 2, "title", "Clear pricing", "Clear pricing", "أسعار واضحة", "Precios claros", "Prix clairs", "Klare Preise"),
        new("home", "hero", 2, "body", "Price, fees and payment plan stated up front.", "Price, fees and payment plan stated up front.", "السعر والرسوم وخطة السداد معلنة من البداية.", "Precio, gastos y plan de pago indicados desde el principio.", "Prix, frais et échéancier annoncés dès le départ.", "Preis, Gebühren und Zahlungsplan von Anfang an genannt."),

        new("home", "stats", 0, "label", "Properties", "Properties", "عقارات", "Propiedades", "Biens", "Objekte"),
        new("home", "stats", 1, "label", "Projects", "Projects", "مشاريع", "Proyectos", "Projets", "Projekte"),
        new("home", "stats", 2, "label", "Languages", "Languages", "لغات", "Idiomas", "Langues", "Sprachen"),

        // ---------------------------------------------------------------- what we offer
        new("offering", "what-you-get", 0, "title",
            "Catalogue and search", "Homes you can search", "وحدات يمكنك البحث فيها", "Propiedades que puede buscar", "Des biens que vous pouvez interroger", "Objekte, die Sie durchsuchen können"),
        new("offering", "what-you-get", 0, "body",
            "Filter by type, city, price and bedrooms; every listing has its own page and URL.",
            "Filter by location, type, status, price and bedrooms, then sort the results. Every home has its own page with its gallery and specifications.",
            "فلترة حسب الموقع والنوع والحالة والسعر وعدد الغرف، ثم ترتيب النتائج. ولكل وحدة صفحتها بمعرض صورها ومواصفاتها.",
            "Filtre por ubicación, tipo, estado, precio y habitaciones, y ordene los resultados. Cada propiedad tiene su página con galería y datos.",
            "Filtrez par emplacement, type, statut, prix et chambres, puis triez les résultats. Chaque bien a sa page avec sa galerie et ses caractéristiques.",
            "Filtern Sie nach Lage, Typ, Status, Preis und Zimmern und sortieren Sie die Ergebnisse. Jedes Objekt hat seine Seite mit Galerie und Ausstattung."),
        new("offering", "what-you-get", 1, "title",
            "Media that stays light", "Projects, with dates", "مشاريع بمواعيد تسليم", "Proyectos, con fechas", "Des projets, avec des dates", "Projekte, mit Terminen"),
        new("offering", "what-you-get", 1, "body",
            "WebP variants at 400, 800, 1200, 1600 and 2400 pixels, plus a 24 pixel placeholder that loads instantly.",
            "Each development shows its units, its status and its delivery date, so you know what is finished and what is still being built.",
            "كل مشروع يعرض وحداته وحالته وموعد تسليمه، لتعرف ما تم تسليمه وما لا يزال قيد الإنشاء.",
            "Cada desarrollo muestra sus unidades, su estado y su fecha de entrega, para saber qué está terminado y qué se sigue construyendo.",
            "Chaque programme montre ses lots, son statut et sa date de livraison, pour savoir ce qui est livré et ce qui se construit encore.",
            "Jedes Projekt zeigt seine Einheiten, seinen Status und sein Fertigstellungsdatum, damit Sie wissen, was fertig ist und was noch gebaut wird."),
        new("offering", "what-you-get", 2, "title",
            "Admin back office", "An advisor who calls back", "مستشار يعاود الاتصال", "Un asesor que devuelve la llamada", "Un conseiller qui rappelle", "Ein Berater, der zurückruft"),
        new("offering", "what-you-get", 2, "body",
            "Every property, project, lead, user and campaign in one place, with a single email to the whole audience.",
            "Your enquiry reaches one named advisor, and the confirmation tells you who will call. Follow-ups have dates, so nothing sits unanswered.",
            "استفسارك يصل إلى مستشار محدد بالاسم، ويخبرك التأكيد بمن سيتصل بك. وللمتابعات مواعيد، فلا يبقى شيء بلا رد.",
            "Su consulta llega a un asesor con nombre y la confirmación dice quién llamará. Los seguimientos tienen fecha, así que nada queda sin respuesta.",
            "Votre demande arrive à un conseiller nommé et la confirmation indique qui appellera. Les relances ont une date, rien ne reste sans réponse.",
            "Ihre Anfrage erreicht einen namentlich genannten Berater, und die Bestätigung nennt, wer anruft. Nachverfolgungen haben Termine, nichts bleibt unbeantwortet."),
        new("offering", "what-you-get", 3, "title",
            "Five languages, one schema", "A viewing you can book", "معاينة يمكنك حجزها", "Una visita que puede reservar", "Une visite que vous pouvez réserver", "Eine Besichtigung, die Sie buchen können"),
        new("offering", "what-you-get", 3, "body",
            "Arabic, English, Spanish, German and French today; a sixth language is a row, not a migration.",
            "Pick a free slot inside working hours and it lands on your advisor's calendar, confirmed.",
            "اختر موعدًا متاحًا داخل ساعات العمل فيُضاف إلى تقويم مستشارك بعد التأكيد.",
            "Elija un hueco libre dentro del horario de trabajo y queda confirmado en el calendario de su asesor.",
            "Choisissez un créneau libre dans les heures de travail : il est confirmé dans le calendrier de votre conseiller.",
            "Wählen Sie eine freie Zeit innerhalb der Arbeitszeiten, und sie wird im Kalender Ihres Beraters bestätigt."),

        new("offering", "how-it-works", 0, "value",
            ".NET 10", "5", "5", "5", "5", "5"),
        new("offering", "how-it-works", 0, "label",
            "API, EF Core, SQL Server", "Languages, Arabic right to left", "لغات، والعربية من اليمين إلى اليسار", "Idiomas, el árabe de derecha a izquierda", "Langues, l'arabe de droite à gauche", "Sprachen, Arabisch von rechts nach links"),
        new("offering", "how-it-works", 1, "value",
            "Angular 21", "1", "1", "1", "1", "1"),
        new("offering", "how-it-works", 1, "label",
            "Design system, tokens, RTL", "Advisor named on every enquiry", "مستشار بالاسم على كل استفسار", "Asesor con nombre en cada consulta", "Conseiller nommé sur chaque demande", "Berater mit Namen bei jeder Anfrage"),
        new("offering", "how-it-works", 2, "value",
            "WebP", "Live", "مباشر", "En vivo", "En direct", "Live"),
        new("offering", "how-it-works", 2, "label",
            "Five widths per image", "Status on every home: available, reserved, sold or off-plan", "حالة كل وحدة: متاحة أو محجوزة أو مباعة أو قيد الإنشاء", "Estado de cada propiedad: disponible, reservada, vendida o sobre plano", "Statut de chaque bien : disponible, réservé, vendu ou sur plan", "Status jedes Objekts: verfügbar, reserviert, verkauft oder im Bau"),
        new("offering", "how-it-works", 3, "value",
            "Multi-tenant", "Confirmed", "مؤكد", "Confirmada", "Confirmée", "Bestätigt"),
        new("offering", "how-it-works", 3, "label",
            "One database, isolated by tenant key", "Viewing time on your advisor's calendar", "موعد المعاينة في تقويم مستشارك", "La hora de la visita en el calendario de su asesor", "L'heure de la visite dans le calendrier de votre conseiller", "Der Besichtigungstermin im Kalender Ihres Beraters")
    };

    /// <summary>The copy for one line in one language, with the default language standing in for anything else.</summary>
    public static string In(string language, string en, string ar, string es, string fr, string de) => language switch
    {
        "ar" => ar,
        "es" => es,
        "fr" => fr,
        "de" => de,
        _ => en
    };

    /// <summary>
    /// Writes the table into a page the seeder has just built: the default language into the entity's own columns,
    /// every other language into a translation row. Items are matched by the order the seed added them, which is
    /// the order they are laid out in, and is why this runs before the sort order is assigned.
    /// </summary>
    public static void Apply(SitePage page, Action<string, string, string, string, string> translate)
    {
        var hero = page.Sections.FirstOrDefault(s => s.Key == "hero");
        if (page.Slug == "home" && hero is not null && string.IsNullOrWhiteSpace(hero.DataJson))
        {
            hero.DataJson = HeroSecondaryJson();
            // The default language reads its label out of the settings above, so only the four others need a row.
            foreach (var (language, label) in HeroSecondary.Where(h => h.Language != "en"))
                translate(language, "section", hero.Id.ToString(), "secondaryLabel", label);
        }

        foreach (var line in Lines.Where(l => l.Page == page.Slug))
        {
            if (line.Section.Length == 0)
            {
                SetPageField(page, line.Field, line.En);
                Translate(translate, "page", page.Id, line.Field, line.En, line.Ar, line.Es, line.Fr, line.De);
                continue;
            }

            var section = page.Sections.FirstOrDefault(s => s.Key == line.Section);
            if (section is null) continue;
            SetSectionField(section, line.Field, line.En);
            Translate(translate, "section", section.Id, line.Field, line.En, line.Ar, line.Es, line.Fr, line.De);
        }

        foreach (var item in Items.Where(i => i.Page == page.Slug))
        {
            var section = page.Sections.FirstOrDefault(s => s.Key == item.Section);
            if (section is null) continue;
            var row = section.Items.OrderBy(i => i.SortOrder).ElementAtOrDefault(item.Index);
            if (row is null) continue;
            if (item.Field == "title") row.Title = item.En;
            else if (item.Field == "body") row.Body = item.En;
            else if (item.Field == "label") row.Label = item.En;
            else if (item.Field == "value") row.Value = item.En;
            Translate(translate, "sectionItem", row.Id, item.Field, item.En, item.Ar, item.Es, item.Fr, item.De);
        }
    }

    private static void Translate(Action<string, string, string, string, string> translate, string ns, Guid key, string field,
        string en, string ar, string es, string fr, string de)
    {
        foreach (var language in Languages)
        {
            var value = In(language, en, ar, es, fr, de);
            // A field with nothing to say in one language keeps the default language rather than an empty row: the
            // reader would otherwise see a blank where every other language has a sentence.
            if (!string.IsNullOrWhiteSpace(value)) translate(language, ns, key.ToString(), field, value);
        }
    }

    private static void SetPageField(SitePage page, string field, string value)
    {
        switch (field)
        {
            case "title": page.Title = value; break;
            case "metaDescription": page.MetaDescription = value; break;
        }
    }

    private static void SetSectionField(SiteSection section, string field, string value)
    {
        switch (field)
        {
            case "eyebrow": section.Eyebrow = value; break;
            case "title": section.Title = value; break;
            case "subtitle": section.Subtitle = value; break;
            case "body": section.Body = value; break;
            case "actionLabel": section.ActionLabel = value; break;
            case "actionUrl": section.ActionUrl = value; break;
        }
    }

    /// <summary>The value a field holds today, so the revision pass can tell an untouched row from an edited one.</summary>
    public static string? Read(SiteSection section, string field) => field switch
    {
        "eyebrow" => section.Eyebrow,
        "title" => section.Title,
        "subtitle" => section.Subtitle,
        "body" => section.Body,
        "actionLabel" => section.ActionLabel,
        "actionUrl" => section.ActionUrl,
        _ => null
    };

    public static string? Read(SitePage page, string field) => field switch
    {
        "title" => page.Title,
        "metaDescription" => page.MetaDescription,
        _ => null
    };

    public static string? Read(SectionItem item, string field) => field switch
    {
        "title" => item.Title,
        "body" => item.Body,
        "label" => item.Label,
        "value" => item.Value,
        _ => null
    };
}
