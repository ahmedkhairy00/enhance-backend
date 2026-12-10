namespace Enhance.Api.Features.Contracts;

/// <summary>One row on the contracts list. Enough to find the contract, not enough to print it.</summary>
public sealed record ContractSummaryDto(Guid Id, string ReferenceNumber, string Type, string Status,
    Guid PropertyId, string UnitTitle, string? ProjectName, string BuyerName, decimal TotalAmount, string Currency,
    DateOnly IssueDate, DateOnly? StartDate, DateOnly? EndDate, Guid? OwnerId, string? OwnerName,
    string? CreatedByName, int Version, int DocumentCount, DateTimeOffset UpdatedAt);

/// <summary>The whole record, plus the two answers the screen needs to draw itself: may this person edit it, may they hand it out.</summary>
public sealed record ContractDetailDto(Guid Id, string ReferenceNumber, string Type, string Status,
    Guid PropertyId, string UnitTitle, string? UnitSlug, string? ProjectName, Guid? LeadId, string? LeadName,
    string SellerName, string? SellerIdentifier, string? SellerAddress, string? SellerRepresentative,
    string BuyerName, string? BuyerIdentifier, string? BuyerAddress, string? BuyerPhone,
    decimal TotalAmount, string Currency, decimal? DepositAmount, int? InstallmentCount, decimal? InstallmentAmount,
    string? PaymentTerms, DateOnly IssueDate, DateOnly? StartDate, DateOnly? EndDate,
    Guid? OwnerId, string? OwnerName, string? CreatedByName, int Version, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, bool CanEdit, bool CanAssign, IReadOnlyList<ContractDocumentDto> Documents);

public sealed record ContractUpsertRequest(
    Guid PropertyId,
    string? Type,
    string? Status,
    string? ReferenceNumber,
    Guid? LeadId,
    string SellerName,
    string? SellerIdentifier,
    string? SellerAddress,
    string? SellerRepresentative,
    string BuyerName,
    string? BuyerIdentifier,
    string? BuyerAddress,
    string? BuyerPhone,
    decimal TotalAmount,
    string? Currency,
    decimal? DepositAmount,
    int? InstallmentCount,
    decimal? InstallmentAmount,
    string? PaymentTerms,
    DateOnly IssueDate,
    DateOnly? StartDate,
    DateOnly? EndDate,
    Guid? OwnerId);

public sealed record ContractStatusRequest(string Status);
public sealed record ContractOwnerRequest(Guid OwnerId);
public sealed record ContractDocumentRequest(string? Language);

/// <summary>
/// A frozen render of the contract body. <see cref="Lines"/> is the body split the way both the print view and the
/// PDF draw it, so the screen and the paper cannot disagree about where a paragraph ends. <see cref="Sheet"/> is the
/// same lines cut apart at the values that were dropped into them, each line with the direction its own words call
/// for, so a reader can lay a line out without guessing where the template's words end and a value begins.
/// </summary>
public sealed record ContractDocumentDto(Guid Id, Guid ContractId, string ReferenceNumber, string LanguageCode,
    string Direction, int ContractVersion, string Title, string Body, IReadOnlyList<string> Lines,
    IReadOnlyList<ContractLineDto> Sheet, DateTimeOffset CreatedAt, string? CreatedByName);

/// <summary>One line of a frozen body, with the words and the values that filled them kept apart.</summary>
public sealed record ContractLineDto(string Direction, IReadOnlyList<ContractLinePartDto> Parts);

/// <summary>A piece of a line: <c>IsValue</c> says this is a value the render dropped in, not the workspace's words.</summary>
public sealed record ContractLinePartDto(string Text, bool IsValue);

public sealed record ContractTemplateDto(string Type, string LanguageCode, string Direction, string Body,
    DateTimeOffset? UpdatedAt, string? UpdatedByName, IReadOnlyList<string> UnknownPlaceholders);

/// <summary>
/// One row of the wording shelf: which contract type, in which language, how long the body is and when it was last
/// saved. A length of zero is a type that still has no wording, which the screen has to show rather than let somebody
/// print a blank paper.
/// </summary>
public sealed record ContractTemplateRowDto(string Type, string LanguageCode, int Length, DateTimeOffset? UpdatedAt,
    string? UpdatedByName);

public sealed record ContractTemplateRequest(string? Type, string? LanguageCode, string? Body);

public sealed record ContractPlaceholderDto(string Key, string Label, string Sample);

/// <summary>
/// What a workspace starts from: no wording of our own, the closed list of tokens it may use, and one worked line
/// per token so the person writing the template can see what each one turns into.
/// </summary>
public sealed record ContractPlaceholdersDto(string Language, string Direction, string Note,
    IReadOnlyList<ContractPlaceholderDto> Items, string Sheet);
