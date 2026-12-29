using System.Security.Claims;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Features.Teams;
using Enhance.Api.Infrastructure.Pdf;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Contracts;

/// <summary>
/// Contracts: the record, the workspace's own wording, the frozen render and the paper that comes out of it.
///
/// Three rules hold across every route here, and each one is enforced on the server rather than by hiding a button:
/// the workspace boundary (the global query filter), the permission component <c>admin.contracts</c> (the endpoint
/// filter on the group), and the object rule below, which is the same one an enquiry and a viewing already follow.
/// </summary>
public static class ContractEndpoints
{
    /// <summary>Draft moves forward to Issued and Signed, and anything not signed can be cancelled.</summary>
    private static readonly Dictionary<ContractStatus, ContractStatus[]> AllowedTransitions = new()
    {
        [ContractStatus.Draft] = [ContractStatus.Issued, ContractStatus.Cancelled],
        [ContractStatus.Issued] = [ContractStatus.Signed, ContractStatus.Cancelled],
        [ContractStatus.Signed] = [ContractStatus.Cancelled],
        [ContractStatus.Cancelled] = []
    };

    private const int ReferenceMax = 40;

    /// <summary>A reference a person types: letters, digits, dash, slash and underscore. Generated ones look like CN-2026-0001.</summary>
    private const string ReferencePattern = @"^[A-Za-z0-9][A-Za-z0-9\-_/ ]{2,39}$";

    public static IEndpointRouteBuilder MapContractEndpoints(this IEndpointRouteBuilder app)
    {
        var contracts = app.MapGroup("/admin/contracts")
            .WithTags("Admin: Contracts")
            .RequireAuthorization("Advisor")
            .RequireComponent(ComponentRegistry.AdminContracts);

        // ---------------------------------------------------------------- the record

        contracts.MapGet("/", async (AppDbContext db, ClaimsPrincipal principal, CancellationToken ct,
            string? status = null, string? type = null, string? q = null, bool? mine = null) =>
        {
            var query = db.Contracts.AsNoTracking()
                .Include(c => c.Property).ThenInclude(p => p!.Project)
                .Include(c => c.Owner)
                .Include(c => c.CreatedBy)
                .Include(c => c.Documents)
                .AsQueryable();

            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();

            if (mine == true)
            {
                if (!TryGetUserId(principal, out var me)) return ApiResults.Forbidden();
                query = query.Where(c => c.OwnerId == me);
            }
            else if (!access.SeesAll)
            {
                // The team's contracts are the team's people plus the paper nobody has picked up yet on the units
                // the team works. Another team's contracts are not in this answer at all.
                var people = access.VisibleUserIds;
                var units = access.ManagedMemberIds;
                query = query.Where(c =>
                    (c.OwnerId != null && people.Contains(c.OwnerId.Value))
                    || (c.OwnerId == null && c.Property != null && c.Property.AgentId != null &&
                        units.Contains(c.Property.AgentId.Value)));
            }

            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ContractStatus>(status, true, out var wanted))
                query = query.Where(c => c.Status == wanted);
            if (!string.IsNullOrWhiteSpace(type) && Enum.TryParse<ContractType>(type, true, out var kind))
                query = query.Where(c => c.Type == kind);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                query = query.Where(c => c.ReferenceNumber.Contains(term)
                                         || c.BuyerName.Contains(term)
                                         || (c.Property != null && c.Property.Title.Contains(term)));
            }

            var rows = await query.OrderByDescending(c => c.UpdatedAt).Take(500).ToListAsync(ct);
            return Results.Ok(rows.Select(ToSummary).ToList());
        })
        .WithName("ListContracts");

        contracts.MapPost("/", async (ContractUpsertRequest request, AppDbContext db, ClaimsPrincipal principal,
            CancellationToken ct) =>
        {
            // A contract is written by the person who sells it or by the person who runs the desk. An editor writes
            // the site, not the paper a customer signs.
            if (!MayWrite(principal))
                return ApiResults.Forbidden("Only an admin, a manager or a salesperson can write a contract.");

            var errors = Validate(request);
            if (errors.Any) return errors.Problem();

            var property = await db.Properties.AsNoTracking().Include(p => p.Project)
                .FirstOrDefaultAsync(p => p.Id == request.PropertyId, ct);
            if (property is null)
                return new FieldErrors().Custom("propertyId", true, "propertyId must be a unit in this workspace.").Problem();

            if (request.LeadId is { } leadId && !await db.Leads.AsNoTracking().AnyAsync(l => l.Id == leadId, ct))
                return new FieldErrors().Custom("leadId", true, "leadId must be an enquiry in this workspace.").Problem();

            TryGetUserId(principal, out var me);

            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();

            var ownerId = request.OwnerId;
            if (ownerId is { } wanted)
            {
                // Handing a contract to somebody else is the manager's move, the same rule the viewing board uses.
                if (!IsManager(principal) && wanted != me)
                    return ApiResults.Forbidden("Only an admin or a manager can give a contract to another person.");
                if (!await db.Users.AsNoTracking().AnyAsync(u => u.Id == wanted && u.IsActive, ct))
                    return new FieldErrors().Custom("ownerId", true, "ownerId must be an active person in this workspace.").Problem();
                // And it is inside the team: a manager does not open a contract on another team's desk.
                if (!access.CoversPerson(wanted))
                    return ApiResults.Forbidden("That person is not on your team.");
            }
            else if (!IsManager(principal))
            {
                ownerId = me;
            }

            var reference = request.ReferenceNumber?.Trim();
            if (!string.IsNullOrWhiteSpace(reference))
            {
                if (await ReferenceTakenAsync(db, reference, null, ct))
                    return ApiResults.Conflict($"The reference {reference} is already used in this workspace. Every contract keeps its own number, including a deleted one.");
            }

            Contract? contract = null;
            // A generated reference is unique by arithmetic, but two people can save at the same instant. The database
            // index is the real guard; this retries with the next number instead of answering a 500.
            for (var attempt = 0; attempt < 5 && contract is null; attempt++)
            {
                contract = Build(request, property, ownerId, me,
                    string.IsNullOrWhiteSpace(reference) ? await NextReferenceAsync(db, ct) : reference);
                db.Contracts.Add(contract);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException) when (string.IsNullOrWhiteSpace(reference) && attempt < 4)
                {
                    db.Entry(contract).State = EntityState.Detached;
                    contract = null;
                }
            }
            if (contract is null) return ApiResults.Conflict("Another contract took that number at the same moment. Try again.");

            contract = await LoadAsync(db, contract.Id, ct);
            return Results.Created($"/api/admin/contracts/{contract!.Id}", ToDetail(contract, access, principal));
        })
        .WithName("CreateContract");

        contracts.MapGet("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var contract = await LoadAsync(db, id, ct);
            if (contract is null) return ApiResults.NotFound("That contract is not in this workspace.");
            if (!MayRead(access, contract)) return NotYours();
            return Results.Ok(ToDetail(contract, access, principal));
        })
        .WithName("GetContract");

        contracts.MapPut("/{id:guid}", async (Guid id, ContractUpsertRequest request, AppDbContext db,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var contract = await LoadAsync(db, id, ct);
            if (contract is null) return ApiResults.NotFound("That contract is not in this workspace.");
            if (!MayRead(access, contract)) return NotYours();

            var errors = Validate(request);
            if (errors.Any) return errors.Problem();

            var property = await db.Properties.AsNoTracking().Include(p => p.Project)
                .FirstOrDefaultAsync(p => p.Id == request.PropertyId, ct);
            if (property is null)
                return new FieldErrors().Custom("propertyId", true, "propertyId must be a unit in this workspace.").Problem();

            if (request.LeadId is { } leadId && !await db.Leads.AsNoTracking().AnyAsync(l => l.Id == leadId, ct))
                return new FieldErrors().Custom("leadId", true, "leadId must be an enquiry in this workspace.").Problem();

            var reference = request.ReferenceNumber?.Trim();
            if (!string.IsNullOrWhiteSpace(reference) && !string.Equals(reference, contract.ReferenceNumber, StringComparison.Ordinal)
                && await ReferenceTakenAsync(db, reference, contract.Id, ct))
                return ApiResults.Conflict($"The reference {reference} is already used in this workspace.");

            // The owner is not something an edit can move: a salesperson editing their own contract keeps it even if
            // the form leaves the owner out, and a manager who wants to move it has the assign route for that.
            var ownerId = contract.OwnerId;
            if (IsManager(principal) && request.OwnerId != contract.OwnerId)
            {
                if (request.OwnerId is { } wanted && !await db.Users.AsNoTracking().AnyAsync(u => u.Id == wanted && u.IsActive, ct))
                    return new FieldErrors().Custom("ownerId", true, "ownerId must be an active person in this workspace.").Problem();
                if (request.OwnerId is { } target && !access.CoversPerson(target))
                    return ApiResults.Forbidden("That person is not on your team.");
                ownerId = request.OwnerId;
            }

            var before = Fingerprint(contract);
            Apply(contract, request, ownerId, string.IsNullOrWhiteSpace(reference) ? contract.ReferenceNumber : reference);
            contract.UpdatedAt = DateTimeOffset.UtcNow;
            // A save that changed nothing must not orphan the document somebody already printed.
            if (Fingerprint(contract) != before) contract.Version += 1;
            await db.SaveChangesAsync(ct);

            contract = await LoadAsync(db, id, ct);
            return Results.Ok(ToDetail(contract!, access, principal));
        })
        .WithName("UpdateContract");

        contracts.MapDelete("/{id:guid}", async (Guid id, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct,
            string? reason = null) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var contract = await LoadAsync(db, id, ct);
            if (contract is null) return ApiResults.NotFound("That contract is not in this workspace.");
            if (!MayRead(access, contract)) return NotYours();

            TryGetUserId(principal, out var me);
            contract.MarkDeleted(me, reason?.Trim());
            contract.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { kind = "contract", id = contract.Id, reference = contract.ReferenceNumber, deleted = true });
        })
        .WithName("DeleteContract");

        contracts.MapPatch("/{id:guid}/status", async (Guid id, ContractStatusRequest request, AppDbContext db,
            ClaimsPrincipal principal, LanguageCatalog languages, CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var contract = await LoadAsync(db, id, ct);
            if (contract is null) return ApiResults.NotFound("That contract is not in this workspace.");
            if (!MayRead(access, contract)) return NotYours();

            if (!Enum.TryParse<ContractStatus>(request.Status, true, out var next))
                return new FieldErrors().Custom("status", true, $"Unknown status '{request.Status}'.")
                    .Code("status", "contract.status_unknown").Problem();
            if (!AllowedTransitions[contract.Status].Contains(next))
                return ApiResults.Conflict(
                    $"A contract that is {contract.Status.ToString().ToLowerInvariant()} cannot become {next.ToString().ToLowerInvariant()}.");

            contract.Status = next;
            contract.UpdatedAt = DateTimeOffset.UtcNow;
            // The version counts the wording and the values a page prints, and a status change is neither. Bumping it
            // here would move the contract past the copy already printed for signature - so the ordinary sequence,
            // print the contract then mark it signed, would orphan the paper the buyer is holding. The update route
            // beside this one already refuses to bump a save that changed nothing, for the same reason.
            await db.SaveChangesAsync(ct);

            if (next == ContractStatus.Issued)
            {
                // An issued contract is the record of what two parties agreed, so its wording is captured the moment
                // it becomes issued rather than the first time somebody prints it. Freezing used to happen only in
                // the documents and pdf routes, which left an issued contract whose wording still followed the
                // template: the same issued contract printed on two different days could be two different papers,
                // and neither copy said which one was the agreement.
                //
                // Every language the workspace has written a body in, because the paper is not only the reader's: a
                // buyer asking for Arabic and a broker printing English must both get what was agreed. Rendering is a
                // substitution over a few hundred characters and a row per language, so it is cheap - the cost of
                // capturing is not a reason to leave the window open.
                var written = await db.ContractTemplates.AsNoTracking()
                    .Where(t => t.Type == contract.Type && t.Body != null && t.Body != "")
                    .Select(t => t.LanguageCode)
                    .Distinct()
                    .ToListAsync(ct);
                foreach (var writtenLanguage in written)
                {
                    var (language, isRtl) = await languages.ResolveAsync(writtenLanguage, null, ct);
                    await FreezeAsync(db, contract, language, isRtl, principal, ct);
                }
            }

            contract = await LoadAsync(db, id, ct);
            return Results.Ok(ToDetail(contract!, access, principal));
        })
        .WithName("SetContractStatus");

        contracts.MapPut("/{id:guid}/owner", async (Guid id, ContractOwnerRequest request, AppDbContext db,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            if (!IsManager(principal)) return ApiResults.Forbidden("Only an admin or a manager can move a contract to another person.");

            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var contract = await LoadAsync(db, id, ct);
            if (contract is null) return ApiResults.NotFound("That contract is not in this workspace.");
            if (!MayRead(access, contract)) return NotYours();

            var owner = await db.Users.FirstOrDefaultAsync(u => u.Id == request.OwnerId && u.IsActive, ct);
            if (owner is null) return ApiResults.NotFound("That person is not in this workspace.");
            // Handing paper out is inside the team: a manager cannot pass a contract to another team's desk.
            if (!access.CoversPerson(owner.Id))
                return ApiResults.Forbidden("That person is not on your team.");

            contract.OwnerId = owner.Id;
            contract.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            contract = await LoadAsync(db, id, ct);
            return Results.Ok(ToDetail(contract!, access, principal));
        })
        .RequireAuthorization("Manager")
        .WithName("AssignContract");

        // ---------------------------------------------------------------- the wording

        contracts.MapGet("/placeholders", async (LanguageCatalog languages, HttpContext http, CancellationToken ct,
            string? lang = null) =>
        {
            var (language, isRtl) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            var arabic = language.StartsWith("ar", StringComparison.OrdinalIgnoreCase);
            var items = ContractPlaceholders.All
                .Select(p => new ContractPlaceholderDto(p.Key, arabic ? p.LabelAr : p.LabelEn, arabic ? p.SampleAr : p.SampleEn))
                .ToList();
            var note = arabic
                ? "قالب العقد فارغ حتى تكتبه أنت. اكتب نص العقد بكلماتك، وضع هذه الرموز في المكان الذي تريد أن يظهر فيه البيان، وستُستبدل بقيم العقد عند الطباعة."
                : "The contract body starts empty: the wording is yours. Write it in your own words and put these tokens where a value belongs; they are replaced with the contract's values when it is printed.";
            return Results.Ok(new ContractPlaceholdersDto(language, isRtl ? "rtl" : "ltr", note, items,
                ContractPlaceholders.Describe(ContractPlaceholders.All, arabic)));
        })
        .WithName("ListContractPlaceholders");

        contracts.MapGet("/template", async (AppDbContext db, LanguageCatalog languages, HttpContext http,
            CancellationToken ct, string? lang = null, string? type = null) =>
        {
            var (language, isRtl) = await languages.ResolveAsync(lang, http.Request.Headers.AcceptLanguage, ct);
            if (!TryType(type, out var kind)) return UnknownType(type);

            var template = await db.ContractTemplates.AsNoTracking()
                .FirstOrDefaultAsync(t => t.Type == kind && t.LanguageCode == language, ct);
            var updatedBy = template?.UpdatedByUserId is { } userId
                ? await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == userId)
                    .Select(u => u.FullName).FirstOrDefaultAsync(ct)
                : null;

            return Results.Ok(new ContractTemplateDto(TypeWord(kind), language, isRtl ? "rtl" : "ltr",
                template?.Body ?? string.Empty, template?.UpdatedAt, updatedBy,
                ContractPlaceholders.Unknown(template?.Body)));
        })
        .WithName("GetContractTemplate");

        // The shelf: every body this workspace has written, in every paper language, including the ones still empty.
        // The screen reads it to show which type has no wording yet instead of letting a blank paper reach a buyer.
        contracts.MapGet("/templates", async (AppDbContext db, CancellationToken ct) =>
        {
            var rows = await db.ContractTemplates.AsNoTracking().ToListAsync(ct);
            var ids = rows.Where(r => r.UpdatedByUserId is not null).Select(r => r.UpdatedByUserId!.Value).Distinct().ToList();
            var names = await db.Users.IgnoreQueryFilters().AsNoTracking()
                .Where(u => ids.Contains(u.Id))
                .Select(u => new { u.Id, u.FullName })
                .ToListAsync(ct);

            var shelf = new List<ContractTemplateRowDto>();
            foreach (var kind in new[] { ContractType.Sale, ContractType.Rent, ContractType.Commercial })
            foreach (var language in PaperLanguages)
            {
                var row = rows.FirstOrDefault(r => r.Type == kind && r.LanguageCode == language);
                var updatedBy = row?.UpdatedByUserId is { } id ? names.FirstOrDefault(n => n.Id == id)?.FullName : null;
                shelf.Add(new ContractTemplateRowDto(TypeWord(kind), language, row?.Body.Length ?? 0, row?.UpdatedAt, updatedBy));
            }
            return Results.Ok(shelf);
        })
        .WithName("ListContractTemplates");

        contracts.MapPut("/template", async (ContractTemplateRequest request, AppDbContext db, LanguageCatalog languages,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            // The body of every contract the workspace issues is an admin decision, not a salesperson's.
            if (!IsManager(principal)) return ApiResults.Forbidden("Only an admin or a manager can change the contract body.");

            var (language, isRtl) = await languages.ResolveAsync(request.LanguageCode, null, ct);
            if (!TryType(request.Type, out var kind)) return UnknownType(request.Type);

            var body = (request.Body ?? string.Empty).Trim();
            if (body.Length > 40_000) return ApiResults.BadRequest("A contract body must be at most 40,000 characters.");

            var unknown = ContractPlaceholders.Unknown(body);
            if (unknown.Count > 0)
                return new FieldErrors()
                    .Custom("body", true, $"These tokens are not in the placeholder list: {string.Join(", ", unknown.Select(u => "{{" + u + "}}"))}.")
                    .Problem();

            var template = await db.ContractTemplates
                .FirstOrDefaultAsync(t => t.Type == kind && t.LanguageCode == language, ct);
            if (template is null)
            {
                template = new ContractTemplate { Type = kind, LanguageCode = language };
                db.ContractTemplates.Add(template);
            }

            TryGetUserId(principal, out var me);
            template.Body = body;
            template.UpdatedAt = DateTimeOffset.UtcNow;
            template.UpdatedByUserId = me;
            await db.SaveChangesAsync(ct);

            return Results.Ok(new ContractTemplateDto(TypeWord(kind), language, isRtl ? "rtl" : "ltr", template.Body,
                template.UpdatedAt, null, ContractPlaceholders.Unknown(template.Body)));
        })
        .WithName("SaveContractTemplate");

        // ---------------------------------------------------------------- the paper

        contracts.MapGet("/{id:guid}/documents", async (Guid id, AppDbContext db, ClaimsPrincipal principal,
            CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var contract = await LoadAsync(db, id, ct);
            if (contract is null) return ApiResults.NotFound("That contract is not in this workspace.");
            if (!MayRead(access, contract)) return NotYours();

            return Results.Ok(contract.Documents
                .OrderByDescending(d => d.CreatedAt)
                .Select(d => ToDocument(d, contract.ReferenceNumber, null))
                .ToList());
        })
        .WithName("ListContractDocuments");

        contracts.MapPost("/{id:guid}/documents", async (Guid id, ContractDocumentRequest request, AppDbContext db,
            ClaimsPrincipal principal, LanguageCatalog languages, CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var contract = await LoadAsync(db, id, ct);
            if (contract is null) return ApiResults.NotFound("That contract is not in this workspace.");
            if (!MayRead(access, contract)) return NotYours();

            var (language, isRtl) = await languages.ResolveAsync(request.Language, null, ct);
            var document = await FreezeAsync(db, contract, language, isRtl, principal, ct);
            if (document is null)
                return ApiResults.Coded(StatusCodes.Status409Conflict, "Conflict",
                    $"This workspace has no {TypeWord(contract.Type)} contract body in {language} yet. An admin writes it on the contract wording screen first.",
                    "contract.no_body_in_language",
                    new Dictionary<string, object?> { ["type"] = TypeWord(contract.Type), ["language"] = language });

            return Results.Ok(ToDocument(document, contract.ReferenceNumber, null));
        })
        .WithName("RenderContract");

        contracts.MapGet("/{id:guid}/pdf", async (Guid id, AppDbContext db, ClaimsPrincipal principal,
            LanguageCatalog languages, ContractPdfWriter pdf, IConfiguration config, CancellationToken ct,
            string? lang = null) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var contract = await LoadAsync(db, id, ct);
            if (contract is null) return ApiResults.NotFound("That contract is not in this workspace.");
            if (!MayRead(access, contract)) return NotYours();

            var (language, isRtl) = await languages.ResolveAsync(lang, null, ct);
            var document = await FreezeAsync(db, contract, language, isRtl, principal, ct);
            if (document is null)
                return ApiResults.Coded(StatusCodes.Status409Conflict, "Conflict",
                    $"This workspace has no {TypeWord(contract.Type)} contract body in {language} yet. An admin writes it on the contract wording screen first.",
                    "contract.no_body_in_language",
                    new Dictionary<string, object?> { ["type"] = TypeWord(contract.Type), ["language"] = language });

            var bytes = pdf.Build(document, await WorkspaceNameAsync(db, ct));
            return Results.File(bytes, "application/pdf", $"{SafeFileName(contract.ReferenceNumber)}-{language}.pdf");
        })
        .WithName("ExportContractPdf");

        contracts.MapGet("/documents/{documentId:guid}", async (Guid documentId, AppDbContext db,
            ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var document = await db.ContractDocuments.AsNoTracking().Include(d => d.Contract).ThenInclude(c => c!.Property)
                .FirstOrDefaultAsync(d => d.Id == documentId, ct);
            if (document?.Contract is null) return ApiResults.NotFound("That document is not in this workspace.");
            if (!MayRead(access, document.Contract)) return NotYours();

            return Results.Ok(ToDocument(document, document.Contract.ReferenceNumber, null));
        })
        .WithName("GetContractDocument");

        contracts.MapGet("/documents/{documentId:guid}/pdf", async (Guid documentId, AppDbContext db,
            ClaimsPrincipal principal, ContractPdfWriter pdf, CancellationToken ct) =>
        {
            var access = await TeamScope.ResolveAsync(db, principal, ct);
            if (access is null) return ApiResults.Forbidden();
            var document = await db.ContractDocuments.AsNoTracking().Include(d => d.Contract).ThenInclude(c => c!.Property)
                .FirstOrDefaultAsync(d => d.Id == documentId, ct);
            if (document?.Contract is null) return ApiResults.NotFound("That document is not in this workspace.");
            if (!MayRead(access, document.Contract)) return NotYours();

            var bytes = pdf.Build(document, await WorkspaceNameAsync(db, ct));
            return Results.File(bytes, "application/pdf",
                $"{SafeFileName(document.Contract.ReferenceNumber)}-{document.LanguageCode}.pdf");
        })
        .WithName("ExportContractDocumentPdf");

        return app;
    }

    // ---------------------------------------------------------------- rules

    /// <summary>The two languages a paper can be printed in. A contract is a paper somebody signs, not a screen.</summary>
    internal static readonly string[] PaperLanguages = { "en", "ar" };

    /// <summary>A type the API accepts: sale, rent or commercial, in any casing, and nothing else.</summary>
    internal static bool TryType(string? value, out ContractType type)
    {
        type = ContractType.Sale;
        if (string.IsNullOrWhiteSpace(value)) return true;
        return Enum.TryParse(value, true, out type) && Enum.IsDefined(typeof(ContractType), type);
    }

    /// <summary>The type as the word the messages use, which is also the word the screen and the API speak.</summary>
    internal static string TypeWord(ContractType type) => type.ToString().ToLowerInvariant();

    private static IResult UnknownType(string? value) => ApiResults.BadRequest(
        $"Unknown contract type '{value}'. A contract is a sale, a rent or a commercial lease.");

    /// <summary>The paper's own title, in the paper's language: a commercial lease is not called a rent.</summary>
    internal static string ContractTitle(ContractType type, string reference, bool arabic) => (arabic, type) switch
    {
        (true, ContractType.Sale) => $"عقد بيع · {reference}",
        (true, ContractType.Rent) => $"عقد إيجار · {reference}",
        (true, _) => $"عقد إيجار تجاري · {reference}",
        (false, ContractType.Sale) => $"Sale contract · {reference}",
        (false, ContractType.Rent) => $"Rent contract · {reference}",
        (false, _) => $"Commercial lease · {reference}"
    };

    internal static bool IsManager(ClaimsPrincipal principal) =>
        principal.IsInRole("Admin") || principal.IsInRole("Manager");

    /// <summary>An editor writes the site, not the paper a customer signs.</summary>
    internal static bool MayWrite(ClaimsPrincipal principal) =>
        principal.IsInRole("Admin") || principal.IsInRole("Manager") || principal.IsInRole("Sales");

    internal static bool TryGetUserId(ClaimsPrincipal principal, out Guid id) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out id);

    /// <summary>
    /// The object rule, in one place: a contract belongs to the person who sells it, and to the team that person is on.
    /// A manager reads their team's contracts and the ones nobody owns yet on the units their team works; a broker
    /// reads their own; the admin reads the workspace. It is the same rule the calendar, the viewings list and the
    /// enquiry board ask, from the same resolver, so a contract cannot be hidden in a list and still open by its id.
    /// </summary>
    internal static bool MayRead(TeamAccess access, Contract contract) =>
        access.CoversOwner(contract.OwnerId) ||
        (contract.OwnerId is null && access.CoversUnassigned(contract.Property?.AgentId));

    /// <summary>
    /// A refusal that does not confirm the row exists. The id is real and in this workspace, but the caller is not
    /// allowed to know that, so the answer is the same one a made-up id gets.
    /// </summary>
    private static IResult NotYours() => ApiResults.NotFound("That contract is not in this workspace.");

    private static FieldErrors Validate(ContractUpsertRequest request)
    {
        var errors = new FieldErrors()
            .Custom("propertyId", request.PropertyId == Guid.Empty, "propertyId is required.")
            // A date the caller did not send reads as the default, and a contract dated 0001-01-01 is not a contract
            // with a missing field - it is a contract nobody checked. The field is named so the editor can mark it.
            .Custom("issueDate", request.IssueDate == default, "issueDate is required.")
            .Length("sellerName", request.SellerName, RuleSet.NameMin, 200)
            .Length("buyerName", request.BuyerName, RuleSet.NameMin, 200)
            .Phone("buyerPhone", request.BuyerPhone)
            .Custom("totalAmount", request.TotalAmount <= 0, "totalAmount must be more than zero.")
            .Custom("totalAmount", request.TotalAmount > 1_000_000_000_000m, "totalAmount is out of range.")
            .Custom("depositAmount", request.DepositAmount is { } deposit && (deposit < 0 || deposit > request.TotalAmount),
                "depositAmount must be between zero and the total amount.")
            .Custom("installmentCount", request.InstallmentCount is { } count && (count < 1 || count > 600),
                "installmentCount must be between 1 and 600.")
            .Custom("installmentAmount", request.InstallmentAmount is { } amount && amount < 0, "installmentAmount cannot be negative.")
            .Custom("paymentTerms", request.PaymentTerms is { Length: > 2000 }, "paymentTerms must be at most 2000 characters.")
            .Custom("sellerIdentifier", request.SellerIdentifier is { Length: > 120 }, "sellerIdentifier must be at most 120 characters.")
            .Custom("buyerIdentifier", request.BuyerIdentifier is { Length: > 120 }, "buyerIdentifier must be at most 120 characters.")
            .Custom("sellerAddress", request.SellerAddress is { Length: > 300 }, "sellerAddress must be at most 300 characters.")
            .Custom("buyerAddress", request.BuyerAddress is { Length: > 300 }, "buyerAddress must be at most 300 characters.")
            .Custom("sellerRepresentative", request.SellerRepresentative is { Length: > 200 }, "sellerRepresentative must be at most 200 characters.")
            .Custom("currency", request.Currency is { Length: > 8 }, "currency must be at most 8 characters.");

        if (!string.IsNullOrWhiteSpace(request.Type) && !Enum.TryParse<ContractType>(request.Type, true, out _))
            errors.Custom("type", true, "type must be sale, rent or commercial.");
        if (!string.IsNullOrWhiteSpace(request.Status) && !Enum.TryParse<ContractStatus>(request.Status, true, out _))
            errors.Custom("status", true, "status must be draft, issued, signed or cancelled.");
        if (!string.IsNullOrWhiteSpace(request.ReferenceNumber))
        {
            errors.Matches("referenceNumber", request.ReferenceNumber, ReferencePattern,
                "referenceNumber must be 3 to 40 characters: letters, digits, dashes, slashes or spaces.");
            errors.Custom("referenceNumber", request.ReferenceNumber.Trim().Length > ReferenceMax,
                $"referenceNumber must be at most {ReferenceMax} characters.");
        }

        return errors;
    }

    private static Contract Build(ContractUpsertRequest request, Property property, Guid? ownerId, Guid me, string reference)
    {
        var contract = new Contract
        {
            ReferenceNumber = reference,
            OwnerId = ownerId,
            CreatedByUserId = me
        };
        // Only the id, never the navigation: the unit was read without tracking, and handing the tracker a detached
        // graph marks the unit and its project as new rows. The response reloads the record with its unit anyway.
        Apply(contract, request, ownerId, reference);
        return contract;
    }

    private static void Apply(Contract contract, ContractUpsertRequest request, Guid? ownerId, string reference)
    {
        contract.PropertyId = request.PropertyId;
        contract.ReferenceNumber = reference;
        contract.Type = Enum.TryParse<ContractType>(request.Type, true, out var type) ? type : contract.Type;
        contract.Status = Enum.TryParse<ContractStatus>(request.Status, true, out var status) ? status : contract.Status;
        contract.LeadId = request.LeadId;

        contract.SellerName = request.SellerName.Trim();
        contract.SellerIdentifier = Clean(request.SellerIdentifier);
        contract.SellerAddress = Clean(request.SellerAddress);
        contract.SellerRepresentative = Clean(request.SellerRepresentative);

        contract.BuyerName = request.BuyerName.Trim();
        contract.BuyerIdentifier = Clean(request.BuyerIdentifier);
        contract.BuyerAddress = Clean(request.BuyerAddress);
        contract.BuyerPhone = Clean(request.BuyerPhone);

        contract.TotalAmount = request.TotalAmount;
        contract.Currency = string.IsNullOrWhiteSpace(request.Currency) ? "EGP" : request.Currency.Trim().ToUpperInvariant();
        contract.DepositAmount = request.DepositAmount;
        contract.InstallmentCount = request.InstallmentCount;
        contract.InstallmentAmount = request.InstallmentAmount;
        contract.PaymentTerms = Clean(request.PaymentTerms);

        contract.IssueDate = request.IssueDate;
        contract.StartDate = request.StartDate;
        contract.EndDate = request.EndDate;
        contract.OwnerId = ownerId;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Everything a printed page can show. A save that leaves all of it the same is not a new version, so a document
    /// that was already printed stays the document of record.
    /// </summary>
    private static string Fingerprint(Contract c) => string.Join('|',
        c.ReferenceNumber, c.Type, c.Status, c.PropertyId, c.LeadId, c.SellerName, c.SellerIdentifier, c.SellerAddress,
        c.SellerRepresentative, c.BuyerName, c.BuyerIdentifier, c.BuyerAddress, c.BuyerPhone,
        c.TotalAmount.ToString(System.Globalization.CultureInfo.InvariantCulture), c.Currency,
        c.DepositAmount?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        c.InstallmentCount?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        c.InstallmentAmount?.ToString(System.Globalization.CultureInfo.InvariantCulture), c.PaymentTerms,
        c.IssueDate, c.StartDate, c.EndDate, c.OwnerId);

    // ---------------------------------------------------------------- reference numbers

    /// <summary>
    /// The next free number for this workspace and this year. Deleted rows are counted too: a reference that was
    /// issued once is never issued again, even to a different contract, because somebody may still hold the paper.
    /// </summary>
    private static async Task<string> NextReferenceAsync(AppDbContext db, CancellationToken ct)
    {
        var prefix = $"CN-{DateTime.UtcNow.Year}-";
        var tenant = db.CurrentTenantId;
        var used = await db.Contracts.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.TenantId == tenant && c.ReferenceNumber.StartsWith(prefix))
            .Select(c => c.ReferenceNumber)
            .ToListAsync(ct);

        var highest = 0;
        foreach (var reference in used)
            if (int.TryParse(reference[prefix.Length..], out var number) && number > highest) highest = number;

        return prefix + (highest + 1).ToString("0000");
    }

    /// <summary>
    /// Uniqueness is per workspace, so the tenant is named here explicitly: IgnoreQueryFilters also lifts the tenant
    /// filter, and a check without it would refuse a number another company already used.
    /// </summary>
    private static async Task<bool> ReferenceTakenAsync(AppDbContext db, string reference, Guid? exceptId, CancellationToken ct)
    {
        var tenant = db.CurrentTenantId;
        return await db.Contracts.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(c => c.TenantId == tenant && c.ReferenceNumber == reference && (exceptId == null || c.Id != exceptId), ct);
    }

    // ---------------------------------------------------------------- loading and shaping

    private static Task<Contract?> LoadAsync(AppDbContext db, Guid id, CancellationToken ct) =>
        db.Contracts
            .Include(c => c.Property).ThenInclude(p => p!.Project)
            .Include(c => c.Owner)
            .Include(c => c.CreatedBy)
            .Include(c => c.Lead)
            .Include(c => c.Documents)
            .FirstOrDefaultAsync(c => c.Id == id, ct);

    /// <summary>
    /// The name on the letterhead: the workspace's own, from the row that workspace is.
    ///
    /// The workspace's own name is the company the customer is dealing with, and every workspace has one from the day
    /// it is created. The brand setting is a fallback and not the first answer, because it is seeded with the product's
    /// own name: reading it first is how every letterhead came out saying "Enhance". The product's name is the last
    /// resort, for a workspace whose row has no name at all.
    /// </summary>
    private static async Task<string> WorkspaceNameAsync(AppDbContext db, CancellationToken ct)
    {
        // The workspace's own name is the company the customer is dealing with, so it wins. The brand setting is the
        // display name the console writes for the page, and it is only a fallback: it is seeded with the product's own
        // name, which is exactly the value that used to end up on the letterhead of every contract.
        var workspace = await db.Tenants.AsNoTracking()
            .Where(t => t.Id == db.CurrentTenantId).Select(t => t.Name).FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(workspace)) return workspace.Trim();

        var brand = await db.SiteSettings.AsNoTracking()
            .Where(s => s.Key == "brand.name").Select(s => s.Value).FirstOrDefaultAsync(ct);

        return string.IsNullOrWhiteSpace(brand) ? "Enhance" : brand.Trim();
    }

    private static string SafeFileName(string reference) =>
        string.Concat(reference.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '-' : ch)).Trim();

    private static ContractSummaryDto ToSummary(Contract c) => new(
        c.Id, c.ReferenceNumber, c.Type.ToString().ToLowerInvariant(), c.Status.ToString().ToLowerInvariant(),
        c.PropertyId, c.Property?.Title ?? string.Empty, c.Property?.Project?.Name,
        c.BuyerName, c.TotalAmount, c.Currency, c.IssueDate, c.StartDate, c.EndDate,
        c.OwnerId, c.Owner?.FullName, c.CreatedBy?.FullName, c.Version, c.Documents.Count, c.UpdatedAt);

    private static ContractDetailDto ToDetail(Contract c, TeamAccess access, ClaimsPrincipal principal) => new(
        c.Id, c.ReferenceNumber, c.Type.ToString().ToLowerInvariant(), c.Status.ToString().ToLowerInvariant(),
        c.PropertyId, c.Property?.Title ?? string.Empty, c.Property?.Slug, c.Property?.Project?.Name,
        c.LeadId, c.Lead?.Name,
        c.SellerName, c.SellerIdentifier, c.SellerAddress, c.SellerRepresentative,
        c.BuyerName, c.BuyerIdentifier, c.BuyerAddress, c.BuyerPhone,
        c.TotalAmount, c.Currency, c.DepositAmount, c.InstallmentCount, c.InstallmentAmount, c.PaymentTerms,
        c.IssueDate, c.StartDate, c.EndDate,
        c.OwnerId, c.Owner?.FullName, c.CreatedBy?.FullName, c.Version, c.CreatedAt, c.UpdatedAt,
        MayWrite(principal) && MayRead(access, c), IsManager(principal),
        c.Documents.OrderByDescending(d => d.CreatedAt).Select(d => ToDocument(d, c.ReferenceNumber, null)).ToList());

    private static ContractDocumentDto ToDocument(ContractDocument d, string reference, string? createdByName) => new(
        d.Id, d.ContractId, reference, d.LanguageCode, d.Direction, d.ContractVersion, d.Title, d.Body,
        ContractPlaceholders.Lines(d.Body),
        ContractPlaceholders.Sheet(d.Body, d.Direction).Select(line => new ContractLineDto(line.Direction,
            line.Parts.Select(part => new ContractLinePartDto(part.Text, part.IsValue)).ToList())).ToList(),
        d.CreatedAt, createdByName);

    /// <summary>
    /// The frozen render for one contract, one language and one version. The first caller writes it; everybody after
    /// that reads the same row, so the page printed in March is the page printed in December.
    /// </summary>
    private static async Task<ContractDocument?> FreezeAsync(AppDbContext db, Contract contract, string language,
        bool isRtl, ClaimsPrincipal principal, CancellationToken ct)
    {
        var existing = await db.ContractDocuments.AsNoTracking()
            .FirstOrDefaultAsync(d => d.ContractId == contract.Id && d.LanguageCode == language
                                      && d.ContractVersion == contract.Version, ct);
        if (existing is not null) return existing;

        // The wording that matches the record: a rent contract prints the rent body, a commercial lease its own, and
        // a type the workspace has not written yet prints nothing rather than the wrong paper.
        var template = await db.ContractTemplates.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Type == contract.Type && t.LanguageCode == language, ct);
        if (template is null || string.IsNullOrWhiteSpace(template.Body)) return null;

        var workspaceName = await WorkspaceNameAsync(db, ct);
        var workspaceAddress = await db.SiteSettings.AsNoTracking()
            .Where(s => s.Key == "contact.address").Select(s => s.Value).FirstOrDefaultAsync(ct);

        var values = ContractPlaceholders.Values(contract, language, workspaceName, workspaceAddress);
        var body = ContractPlaceholders.Render(template.Body, values);
        var title = ContractTitle(contract.Type, contract.ReferenceNumber,
            language.StartsWith("ar", StringComparison.OrdinalIgnoreCase));

        TryGetUserId(principal, out var me);
        var document = new ContractDocument
        {
            ContractId = contract.Id,
            LanguageCode = language,
            Direction = isRtl ? "rtl" : "ltr",
            ContractVersion = contract.Version,
            Title = title,
            Body = body,
            CreatedByUserId = me
        };
        db.ContractDocuments.Add(document);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two people printed the same contract at the same second: the other row is the document of record.
            db.Entry(document).State = EntityState.Detached;
            return await db.ContractDocuments.AsNoTracking()
                .FirstOrDefaultAsync(d => d.ContractId == contract.Id && d.LanguageCode == language
                                          && d.ContractVersion == contract.Version, ct);
        }
        return document;
    }
}
