using Enhance.Api.Domain;

namespace Enhance.Api.Data;

/// <summary>
/// The words on the platform's own front page, the one at the root. They live here for the same reason the landing
/// and offering copy does: the seeder writes them when a database is first built, and one table owns them, so a
/// change cannot reach a new database and miss an old one.
///
/// The page sells the product to the person who signs for it, the owner of a brokerage or the sales director who
/// runs the team. It is not a workspace site: no listings, no search, no viewings, and nothing here promises what the
/// product does not do today. A customer's own site is the template, served at /s/&lt;slug&gt;.
/// </summary>
public static class PlatformCopy
{
    /// <summary>One field of the page or of a section, and of the nth item inside a section when <c>Index</c> is set.</summary>
    public sealed record Line(string Section, string Field, int? Index, string En, string Ar, string Es, string Fr, string De);

    public const string PageSlug = "platform";

    public static readonly Line[] Lines =
    {
        new("hero", "eyebrow", null, "FOR REAL ESTATE BROKERAGES",
            "لشركات الوساطة العقارية",
            "PARA AGENCIAS INMOBILIARIAS",
            "POUR LES AGENCES IMMOBILIÈRES",
            "FÜR IMMOBILIENMAKLER"),
        new("hero", "title", null, "The place your brokerage works from.",
            "المكان الذي تعمل منه شركتك.",
            "El lugar desde el que trabaja su agencia.",
            "L'endroit d'où travaille votre agence.",
            "Der Ort, von dem aus Ihre Maklerfirma arbeitet."),
        new("hero", "subtitle", null, "Listings, enquiries, viewings, contracts and the site that carries them, in one workspace your team signs into every morning.",
            "الوحدات والاستفسارات والمعاينات والعقود والموقع الذي يحملها، في مساحة عمل واحدة يدخلها فريقك كل صباح.",
            "Propiedades, consultas, visitas, contratos y la web que los sostiene, en un espacio de trabajo al que su equipo entra cada mañana.",
            "Biens, demandes, visites, contrats et le site qui les porte, dans un espace de travail où votre équipe entre chaque matin.",
            "Objekte, Anfragen, Besichtigungen, Verträge und die Website, die sie trägt – in einem Arbeitsbereich, in den sich Ihr Team jeden Morgen anmeldet."),
        new("hero", "actionLabel", null, "Start a trial",
            "ابدأ تجربة",
            "Empezar una prueba",
            "Commencer un essai",
            "Test starten"),
        new("hero", "secondaryLabel", null, "Talk to us",
            "تحدث إلينا",
            "Hable con nosotros",
            "Parlez-nous",
            "Sprechen Sie mit uns"),
        new("holds", "title", null, "What the workspace holds",
            "ما تحتويه مساحة العمل",
            "Lo que contiene el espacio de trabajo",
            "Ce que contient l'espace de travail",
            "Was der Arbeitsbereich enthält"),
        new("holds", "title", 0, "Listings and projects",
            "الوحدات والمشاريع",
            "Propiedades y proyectos",
            "Biens et projets",
            "Objekte und Projekte"),
        new("holds", "body", 0, "Units and off-plan projects with their photographs, plans, price and status, published to your own site the moment you save them.",
            "وحدات ومشاريع تحت الإنشاء بصورها ومخططاتها وسعرها وحالتها، تُنشر على موقعك لحظة حفظها.",
            "Unidades y proyectos sobre plano con sus fotografías, planos, precio y estado, publicados en su propia web en el momento en que los guarda.",
            "Biens et projets sur plan avec leurs photographies, plans, prix et statut, publiés sur votre propre site au moment où vous les enregistrez.",
            "Objekte und Projekte im Bau mit Fotos, Plänen, Preis und Status, die im Moment des Speicherns auf Ihrer eigenen Website erscheinen."),
        new("holds", "title", 1, "Enquiries",
            "الاستفسارات",
            "Consultas",
            "Demandes",
            "Anfragen"),
        new("holds", "body", 1, "Every enquiry from the site, the portals and the phone lands in one place with the unit it came from, and is owned by a named advisor.",
            "كل استفسار من الموقع والبوابات والهاتف يصل إلى مكان واحد مع الوحدة التي جاء منها، وله مستشار بالاسم.",
            "Cada consulta de la web, los portales y el teléfono llega a un solo lugar con la unidad de la que viene, y tiene un asesor con nombre.",
            "Chaque demande venue du site, des portails et du téléphone arrive au même endroit avec le bien dont elle vient, et appartient à un conseiller nommé.",
            "Jede Anfrage von der Website, den Portalen und dem Telefon landet an einer Stelle, mit dem Objekt, aus dem sie kam, und gehört einem namentlich genannten Berater."),
        new("holds", "title", 2, "Viewings",
            "المعاينات",
            "Visitas",
            "Visites",
            "Besichtigungen"),
        new("holds", "body", 2, "A visitor picks a time from the advisor's own calendar. The booking appears in the workspace and in the advisor's diary.",
            "يختار الزائر موعدًا من تقويم المستشار نفسه. يظهر الحجز في مساحة العمل وفي مفكرة المستشار.",
            "El visitante elige una hora del calendario del propio asesor. La reserva aparece en el espacio de trabajo y en la agenda del asesor.",
            "Le visiteur choisit une heure dans le calendrier du conseiller. La réservation apparaît dans l'espace de travail et dans l'agenda du conseiller.",
            "Ein Interessent wählt eine Zeit aus dem Kalender des Beraters. Die Buchung erscheint im Arbeitsbereich und im Terminkalender des Beraters."),
        new("holds", "title", 3, "Contracts",
            "العقود",
            "Contratos",
            "Contrats",
            "Verträge"),
        new("holds", "body", 3, "The paper itself: both parties, amounts, payment terms and dates, on your own wording, printed as a frozen copy or a PDF.",
            "الورقة نفسها: الطرفان والمبالغ وشروط السداد والتواريخ، بصياغتكم، تُطبع كنسخة محفوظة أو ملف PDF.",
            "El documento en sí: las dos partes, importes, condiciones de pago y fechas, con su propio texto, impreso como copia congelada o en PDF.",
            "Le document lui-même : les deux parties, les montants, les conditions de paiement et les dates, dans votre propre texte, imprimé en copie figée ou en PDF.",
            "Das Papier selbst: beide Parteien, Beträge, Zahlungsbedingungen und Daten, in Ihrer eigenen Formulierung, gedruckt als eingefrorene Kopie oder als PDF."),
        new("who", "title", null, "Who it is for",
            "لمن هذه المنصة",
            "Para quién es",
            "Pour qui c'est",
            "Für wen es ist"),
        new("who", "subtitle", null, "Brokerages selling at the top of the market in Egypt, the UAE and the Gulf. The owner signs, the sales director runs the desk, the advisors work the enquiries, and marketing publishes the site.",
            "شركات وساطة تبيع في أعلى شريحة من السوق في مصر والإمارات والخليج. المالك يتعاقد، ومدير المبيعات يدير المكتب، والمستشارون يعملون على الاستفسارات، والتسويق ينشر الموقع.",
            "Agencias que venden en el tramo alto del mercado en Egipto, los Emiratos y el Golfo. El propietario firma, el director comercial lleva el equipo, los asesores trabajan las consultas y marketing publica la web.",
            "Des agences qui vendent dans le haut du marché en Égypte, aux Émirats et dans le Golfe. Le propriétaire signe, le directeur commercial tient le desk, les conseillers travaillent les demandes et le marketing publie le site.",
            "Maklerfirmen, die im oberen Marktsegment in Ägypten, den VAE und am Golf verkaufen. Der Inhaber unterschreibt, der Vertriebsleiter führt den Tisch, die Berater bearbeiten die Anfragen, und das Marketing veröffentlicht die Website."),
        new("who", "title", 0, "Owner",
            "المالك",
            "Propietario",
            "Propriétaire",
            "Inhaber"),
        new("who", "body", 0, "Sees the figures, sets who may do what.",
            "يرى الأرقام ويحدد من يفعل ماذا.",
            "Ve las cifras y decide quién puede hacer qué.",
            "Voit les chiffres et décide qui peut faire quoi.",
            "Sieht die Zahlen und legt fest, wer was darf."),
        new("who", "title", 1, "Sales director",
            "مدير المبيعات",
            "Director comercial",
            "Directeur commercial",
            "Vertriebsleiter"),
        new("who", "body", 1, "Runs the desk and the follow-up.",
            "يدير المكتب والمتابعة.",
            "Lleva el equipo y el seguimiento.",
            "Tient le desk et le suivi.",
            "Führt den Tisch und die Nachverfolgung."),
        new("who", "title", 2, "Advisor",
            "المستشار",
            "Asesor",
            "Conseiller",
            "Berater"),
        new("who", "body", 2, "Works the enquiries they own.",
            "يعمل على الاستفسارات المسندة إليه.",
            "Trabaja las consultas que le pertenecen.",
            "Travaille les demandes qui lui appartiennent.",
            "Bearbeitet die Anfragen, die ihm gehören."),
        new("who", "title", 3, "Marketing",
            "التسويق",
            "Marketing",
            "Marketing",
            "Marketing"),
        new("who", "body", 3, "Publishes the site and the listings.",
            "ينشر الموقع والوحدات.",
            "Publica la web y las propiedades.",
            "Publie le site et les biens.",
            "Veröffentlicht die Website und die Objekte."),
        new("day", "title", null, "A day with it",
            "يوم مع المنصة",
            "Un día con ella",
            "Une journée avec elle",
            "Ein Tag damit"),
        new("day", "title", 0, "Morning",
            "الصباح",
            "Mañana",
            "Matin",
            "Morgen"),
        new("day", "body", 0, "The overnight enquiries are waiting, each one already tied to a unit and an advisor.",
            "استفسارات الليل في انتظارك، كل واحد منها مرتبط بوحدة ومستشار.",
            "Las consultas de la noche esperan, cada una ya ligada a una unidad y a un asesor.",
            "Les demandes de la nuit attendent, chacune déjà liée à un bien et à un conseiller.",
            "Die Anfragen der Nacht warten, jede bereits mit einem Objekt und einem Berater verbunden."),
        new("day", "title", 1, "Midday",
            "منتصف النهار",
            "Mediodía",
            "Midi",
            "Mittag"),
        new("day", "body", 1, "A new unit goes up with its photographs; it is on the site before the photographer leaves.",
            "وحدة جديدة تُنشر بصورها؛ تكون على الموقع قبل أن يغادر المصور.",
            "Una unidad nueva sube con sus fotografías; está en la web antes de que se vaya el fotógrafo.",
            "Un nouveau bien monte avec ses photographies ; il est sur le site avant que le photographe ne parte.",
            "Ein neues Objekt geht mit seinen Fotos online; es steht auf der Website, bevor der Fotograf geht."),
        new("day", "title", 2, "Afternoon",
            "بعد الظهر",
            "Tarde",
            "Après-midi",
            "Nachmittag"),
        new("day", "body", 2, "A viewing is booked into an advisor's calendar from the site, and confirmed.",
            "تُحجز معاينة في تقويم المستشار من الموقع، وتُؤكَّد.",
            "Una visita se reserva en el calendario de un asesor desde la web, y se confirma.",
            "Une visite se réserve dans le calendrier d'un conseiller depuis le site, et se confirme.",
            "Eine Besichtigung wird von der Website aus in den Kalender eines Beraters gebucht und bestätigt."),
        new("day", "title", 3, "Evening",
            "المساء",
            "Noche",
            "Soir",
            "Abend"),
        new("day", "body", 3, "The owner reads the day: what came in, what was answered, what is still open.",
            "يقرأ المالك يومه: ما وصل، وما تم الرد عليه، وما لا يزال مفتوحًا.",
            "El propietario lee el día: qué entró, qué se respondió, qué sigue abierto.",
            "Le propriétaire lit la journée : ce qui est entré, ce qui a été répondu, ce qui reste ouvert.",
            "Der Inhaber liest den Tag: was hereinkam, was beantwortet wurde, was noch offen ist."),
        new("evidence", "title", null, "What the desk looks like",
            "كيف يبدو مكتب العمل",
            "Cómo es el escritorio",
            "À quoi ressemble le desk",
            "Wie der Tisch aussieht"),
        new("evidence", "subtitle", null, "The enquiries screen from a workspace: each one with the unit it came from, the advisor who owns it and where it stands.",
            "شاشة الاستفسارات من مساحة عمل: كل استفسار مع الوحدة التي جاء منها، والمستشار المسؤول عنه، وحالته.",
            "La pantalla de consultas de un espacio de trabajo: cada una con la unidad de la que viene, el asesor que la lleva y en qué punto está.",
            "L'écran des demandes d'un espace de travail : chacune avec le bien dont elle vient, le conseiller qui la porte et son état.",
            "Die Anfragen-Ansicht aus einem Arbeitsbereich: jede mit dem Objekt, aus dem sie kam, dem zuständigen Berater und ihrem Stand."),
        new("gate-gets", "title", null, "What a brokerage gets",
            "ما تحصل عليه الشركة",
            "Lo que recibe una agencia",
            "Ce qu'une agence reçoit",
            "Was eine Maklerfirma bekommt"),
        new("gate-gets", "title", 0, "Listings and projects with their media, on your own site",
            "الوحدات والمشاريع بوسائطها، على موقعك",
            "Propiedades y proyectos con sus medios, en su propia web",
            "Biens et projets avec leurs médias, sur votre propre site",
            "Objekte und Projekte mit ihren Medien, auf Ihrer eigenen Website"),
        new("gate-gets", "title", 1, "Enquiries that reach a named advisor",
            "استفسارات تصل إلى مستشار بالاسم",
            "Consultas que llegan a un asesor con nombre",
            "Des demandes qui atteignent un conseiller nommé",
            "Anfragen, die einen namentlich genannten Berater erreichen"),
        new("gate-gets", "title", 2, "Viewings booked online, into the advisor's calendar",
            "معاينات تُحجز إلكترونيًا في تقويم المستشار",
            "Visitas reservadas en línea, en el calendario del asesor",
            "Des visites réservées en ligne, dans le calendrier du conseiller",
            "Online gebuchte Besichtigungen im Kalender des Beraters"),
        new("gate-gets", "title", 3, "Contracts: the record, your own wording, a frozen copy per print and a PDF",
            "العقود: السجل، وصياغتكم، ونسخة محفوظة لكل طباعة، وملف PDF",
            "Contratos: el registro, su propio texto, una copia congelada por impresión y un PDF",
            "Contrats : le registre, votre propre texte, une copie figée par impression et un PDF",
            "Verträge: der Datensatz, Ihre eigene Formulierung, eine eingefrorene Kopie je Druck und ein PDF"),
        new("gate-gets", "title", 4, "Reports on what the team did with what came in",
            "تقارير عما فعله الفريق بما وصل",
            "Informes de lo que el equipo hizo con lo que entró",
            "Des rapports sur ce que l'équipe a fait de ce qui est entré",
            "Berichte darüber, was das Team mit dem Erhaltenen getan hat"),
        new("gate-gets", "title", 5, "Five languages, Arabic right to left",
            "خمس لغات، والعربية من اليمين إلى اليسار",
            "Cinco idiomas, con el árabe de derecha a izquierda",
            "Cinq langues, l'arabe de droite à gauche",
            "Fünf Sprachen, Arabisch von rechts nach links"),
        new("gate-gets", "title", 6, "A public site for the workspace, at its own address",
            "موقع عام لمساحة العمل، على عنوانها الخاص",
            "Una web pública para el espacio de trabajo, en su propia dirección",
            "Un site public pour l'espace de travail, à sa propre adresse",
            "Eine öffentliche Website für den Arbeitsbereich, unter eigener Adresse"),
        new("gate-gets", "title", 7, "A team with roles and permissions",
            "فريق بأدوار وصلاحيات",
            "Un equipo con roles y permisos",
            "Une équipe avec des rôles et des permissions",
            "Ein Team mit Rollen und Berechtigungen"),
        new("gate-nots", "title", null, "What it does not do",
            "ما لا تفعله",
            "Lo que no hace",
            "Ce qu'il ne fait pas",
            "Was es nicht tut"),
        new("gate-nots", "title", 0, "Reservations or holds on a unit",
            "حجز الوحدات أو تعليقها",
            "Reservas o bloqueos de una unidad",
            "Réservations ou blocages d'un bien",
            "Reservierungen oder Vormerkungen auf ein Objekt"),
        new("gate-nots", "title", 1, "Offers and counter-offers",
            "العروض والعروض المضادة",
            "Ofertas y contraofertas",
            "Offres et contre-offres",
            "Angebote und Gegenangebote"),
        new("gate-nots", "title", 2, "Commission, payouts or accounting",
            "العمولة أو المدفوعات أو المحاسبة",
            "Comisiones, pagos o contabilidad",
            "Commission, versements ou comptabilité",
            "Provision, Auszahlungen oder Buchhaltung"),
        new("gate-nots", "title", 3, "Rentals and tenancy management",
            "الإيجار وإدارة الإيجارات",
            "Alquileres y gestión de arrendamientos",
            "Location et gestion des baux",
            "Miete und Verwaltung von Mietverhältnissen"),
        new("gate-nots", "title", 4, "A document store beyond the contract paper",
            "مستودع مستندات يتجاوز ورقة العقد",
            "Un archivo de documentos más allá del papel del contrato",
            "Un coffre de documents au-delà du papier du contrat",
            "Ein Dokumentenspeicher über das Vertragspapier hinaus"),
        new("gate-nots", "title", 5, "Lead activity history and duplicate detection",
            "سجل نشاط العملاء المحتملين وكشف التكرار",
            "Historial de actividad de clientes y detección de duplicados",
            "Historique d'activité des prospects et détection des doublons",
            "Verlauf der Interessentenaktivität und Dublettenprüfung"),
        new("gate-nots", "title", 6, "Portal publishing and a WhatsApp desk inside the app",
            "النشر على البوابات ومكتب واتساب داخل التطبيق",
            "Publicación en portales y un escritorio de WhatsApp dentro de la aplicación",
            "Publication sur les portails et un desk WhatsApp dans l'application",
            "Portalveröffentlichung und ein WhatsApp-Tisch in der App"),
        new("gate-nots", "title", 7, "A forgotten-password link: changing a password needs you signed in",
            "رابط نسيت كلمة المرور: تغييرها يتطلب تسجيل الدخول",
            "Un enlace de contraseña olvidada: cambiar la contraseña exige estar dentro",
            "Un lien mot de passe oublié : changer de mot de passe demande d'être connecté",
            "Ein Link für vergessene Passwörter: Passwortänderung setzt eine Anmeldung voraus"),
        new("close", "title", null, "Start with your own workspace",
            "ابدأ بمساحة عملك",
            "Empiece con su propio espacio de trabajo",
            "Commencez par votre propre espace de travail",
            "Beginnen Sie mit Ihrem eigenen Arbeitsbereich"),
        new("close", "subtitle", null, "Publish a listing, take an enquiry and print a contract before you decide anything.",
            "انشر وحدة، واستقبل استفسارًا، واطبع عقدًا قبل أن تقرر شيئًا.",
            "Publique una propiedad, reciba una consulta e imprima un contrato antes de decidir nada.",
            "Publiez un bien, recevez une demande et imprimez un contrat avant de décider quoi que ce soit.",
            "Veröffentlichen Sie ein Objekt, nehmen Sie eine Anfrage an und drucken Sie einen Vertrag, bevor Sie sich entscheiden."),
    };

    /// <summary>
    /// The page as the seeder builds it: nine sections with their items, and every word from the table above. The
    /// seeder and the pass that adds the page to a database built before it existed both call this, so the two cannot
    /// disagree about what the page is or say different words.
    ///
    /// Two of the nine start hidden, because neither has anything true to show yet: the desk screenshot until a
    /// picture is put in it, and the price until there is an offer to name. A block that says nothing is worse than a
    /// block that is not there, and the operator turns each one on in the console when it is filled.
    /// </summary>
    public static SitePage BuildPage(Action<string, string, string, string, string> translate)
    {
        var page = new SitePage { Title = "Enhance", Slug = PageSlug };
        Section(page, "hero", SectionKind.Hero, "", "", "", null, "", "/signup");
        Section(page, "holds", SectionKind.Offering, "", "", null, null, null, null);
        Section(page, "who", SectionKind.RichText, "", "", null, "", null, null);
        Section(page, "day", SectionKind.Stats, "", "", null, null, null, null);
        Section(page, "evidence", SectionKind.RichText, "", "", null, "", null, null, hidden: true);
        Section(page, "gate-gets", SectionKind.RichText, "", "", null, "", null, null);
        Section(page, "gate-nots", SectionKind.RichText, "", "", null, "", null, null);
        Section(page, "price", SectionKind.RichText, "", "", null, "", null, null, hidden: true);
        Section(page, "close", SectionKind.Cta, "", "", null, "", "", "/signup");

        foreach (var key in new[] { "holds", "who", "day", "gate-gets", "gate-nots" })
        {
            var section = page.Sections.First(s => s.Key == key);
            var count = key is "holds" or "who" or "day" ? 4 : 8;
            for (var i = 0; i < count; i++)
                section.Items.Add(new SectionItem { SortOrder = i });
        }

        Apply(page, translate);
        return page;
    }

    private static void Section(SitePage page, string key, SectionKind kind, string? eyebrow, string title,
        string? subtitle, string? body, string? actionLabel, string? actionUrl, bool hidden = false)
    {
        page.Sections.Add(new SiteSection
        {
            PageId = page.Id,
            Key = key,
            SortOrder = page.Sections.Count,
            Kind = kind,
            IsPublished = !hidden,
            Eyebrow = eyebrow,
            Title = title,
            Subtitle = subtitle,
            Body = body,
            ActionLabel = actionLabel,
            ActionUrl = actionUrl
        });
    }

    /// <summary>Every language apart from the default one, which lives in the entity's own column.</summary>
    public static readonly string[] Languages = { "ar", "es", "fr", "de" };

    public static string In(string language, string en, string ar, string es, string fr, string de) => language switch
    {
        "ar" => ar,
        "es" => es,
        "fr" => fr,
        "de" => de,
        _ => en
    };

    /// <summary>Writes the table into the page the seeder has just built, in the default language and the four others.</summary>
    public static void Apply(SitePage page, Action<string, string, string, string, string> translate)
    {
        foreach (var line in Lines)
        {
            var section = page.Sections.FirstOrDefault(s => s.Key == line.Section);
            if (section is null) continue;

            if (line.Index is null)
            {
                Set(section, line.Field, line.En);
                Translate(translate, section.Id, line.Field, line);
                continue;
            }

            var item = section.Items.OrderBy(i => i.SortOrder).ElementAtOrDefault(line.Index.Value);
            if (item is null) continue;
            if (line.Field == "title") item.Title = line.En;
            else if (line.Field == "body") item.Body = line.En;
            Translate(translate, item.Id, line.Field, line);
        }
    }

    private static void Translate(Action<string, string, string, string, string> translate, Guid key, string field, Line line)
    {
        foreach (var language in Languages)
        {
            var value = In(language, line.En, line.Ar, line.Es, line.Fr, line.De);
            if (!string.IsNullOrWhiteSpace(value)) translate(language, field == "title" && line.Index is not null ? "sectionItem" : field == "body" && line.Index is not null ? "sectionItem" : "section", key.ToString(), field, value);
        }
    }

    private static void Set(SiteSection section, string field, string value)
    {
        switch (field)
        {
            case "eyebrow": section.Eyebrow = value; break;
            case "title": section.Title = value; break;
            case "subtitle": section.Subtitle = value; break;
            case "body": section.Body = value; break;
            case "actionLabel": section.ActionLabel = value; break;
            default: break;
        }
    }
}
