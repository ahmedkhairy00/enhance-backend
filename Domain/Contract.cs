namespace Enhance.Api.Domain;

/// <summary>
/// A contract the workspace issues for one unit: a sale or a rent, between two named parties, with the money and the
/// dates written down. The wording of the body is not in the code and never will be: it is a template the workspace
/// owns (<see cref="ContractTemplate"/>), and the text a person prints is the frozen render of that template for one
/// version of this record (<see cref="ContractDocument"/>), so a copy handed over in March still reads the same in
/// December even after the template or the record changed.
///
/// Who may see it follows the same object rule as an enquiry and a viewing: the person it belongs to, their manager
/// and the workspace admin, and nobody outside the workspace.
/// </summary>
public class Contract : ITenantEntity, ISoftDeletable
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Unique inside the workspace, assigned on create and kept for the life of the record, including a deleted one.</summary>
    public string ReferenceNumber { get; set; } = string.Empty;

    public ContractType Type { get; set; } = ContractType.Sale;
    public ContractStatus Status { get; set; } = ContractStatus.Draft;

    /// <summary>The unit the contract is about. A contract is always about one unit.</summary>
    public Guid PropertyId { get; set; }
    public Property? Property { get; set; }

    /// <summary>The enquiry this contract came out of, when it came out of one.</summary>
    public Guid? LeadId { get; set; }
    public Lead? Lead { get; set; }

    // The two parties, written as they will appear on the paper. A customer is not required to exist anywhere else
    // in the workspace: a buyer who never sent an enquiry still signs a contract.
    public string SellerName { get; set; } = string.Empty;
    public string? SellerIdentifier { get; set; }
    public string? SellerAddress { get; set; }
    public string? SellerRepresentative { get; set; }

    public string BuyerName { get; set; } = string.Empty;
    public string? BuyerIdentifier { get; set; }
    public string? BuyerAddress { get; set; }
    public string? BuyerPhone { get; set; }

    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "EGP";
    public decimal? DepositAmount { get; set; }
    public int? InstallmentCount { get; set; }
    public decimal? InstallmentAmount { get; set; }
    public string? PaymentTerms { get; set; }

    public DateOnly IssueDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }

    /// <summary>Bumped by every save that changes a value, so a frozen document names the version it was rendered from.</summary>
    public int Version { get; set; } = 1;

    /// <summary>The person this contract belongs to. A contract created by an admin is unassigned until a manager hands it out.</summary>
    public Guid? OwnerId { get; set; }
    public AppUser? Owner { get; set; }

    public Guid CreatedByUserId { get; set; }
    public AppUser? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? DeletedReason { get; set; }

    public ICollection<ContractDocument> Documents { get; set; } = new List<ContractDocument>();
}

/// <summary>
/// The body of a contract as this workspace writes it, one row per contract type and language. The product ships no
/// legal text: a new workspace starts with an empty body and the placeholder catalogue, and fills it in with its own
/// wording. A sale, a rent and a commercial lease are three different papers, so a workspace keeps three bodies, and
/// printing a contract reads the body of the contract's own type.
/// </summary>
public class ContractTemplate : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Which kind of contract this body is for. One body per type per language per workspace.</summary>
    public ContractType Type { get; set; } = ContractType.Sale;

    /// <summary>Which language this body is written in.</summary>
    public string LanguageCode { get; set; } = "en";

    public string Body { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UpdatedByUserId { get; set; }
}

/// <summary>
/// One frozen render: the template, with the record's values in place of its placeholders, exactly as it was when
/// somebody printed it. Nothing edits a document after it is written; a changed contract produces a new one for the
/// new version, and an old one is still readable by its id. That is what makes a printed copy trustworthy.
/// </summary>
public class ContractDocument : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ContractId { get; set; }
    public Contract? Contract { get; set; }

    public string LanguageCode { get; set; } = "en";

    /// <summary>"rtl" or "ltr", decided when the document was rendered so a reprint cannot be laid out differently.</summary>
    public string Direction { get; set; } = "ltr";

    /// <summary>The contract version this was rendered from.</summary>
    public int ContractVersion { get; set; }

    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? CreatedByUserId { get; set; }
}
