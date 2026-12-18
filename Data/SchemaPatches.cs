using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Data;

/// <summary>
/// Additive schema changes for databases that already exist. EF migrations are the plan of record, but the
/// tool is not available in this environment, so these run at startup: every statement is guarded by a
/// existence check, so running them twice changes nothing. When a migration is generated later it must
/// describe exactly these columns and tables.
/// </summary>
public static class SchemaPatches
{
    private static readonly (string Table, string Column, string SqliteType, string SqlServerType)[] Columns =
    {
        ("MediaAssets", "StorageFileId", "TEXT", "nvarchar(120)"),
        ("MediaAssets", "StorageUrl", "TEXT", "nvarchar(600)"),
        // The poster frame of a video, and its id in the store. They went into the entity with the media store and
        // were left out of this list, so a database created before them failed every query that touched a media
        // asset: the model asks for a column the table does not have. The coverage test keeps this from happening
        // again.
        ("MediaAssets", "PosterFileId", "TEXT", "nvarchar(120)"),
        ("MediaAssets", "PosterUrl", "TEXT", "nvarchar(600)"),
        // The poster frame of a video, and its id in the store. They went into the entity with the media store and
        // were left out of this list, so a database created before them failed every query that touched a media
        // asset: the model asks for a column the table does not have. The coverage test below the model keeps this
        // from happening again.
        ("MediaVariants", "StorageFileId", "TEXT", "nvarchar(120)"),
        ("MediaVariants", "StorageUrl", "TEXT", "nvarchar(600)"),
        ("Projects", "ApprovalReference", "TEXT", "nvarchar(120)"),
        ("Projects", "ApprovalAuthority", "TEXT", "nvarchar(160)"),
        ("Projects", "ImageUrl", "TEXT", "nvarchar(600)"),
        ("Projects", "Latitude", "REAL", "float"),
        ("Projects", "Longitude", "REAL", "float"),
        ("Projects", "DeletedAt", "TEXT", "datetimeoffset"),
        ("Projects", "DeletedByUserId", "TEXT", "uniqueidentifier"),
        ("Projects", "DeletedReason", "TEXT", "nvarchar(300)"),
        ("Properties", "DeletedAt", "TEXT", "datetimeoffset"),
        ("Properties", "DeletedByUserId", "TEXT", "uniqueidentifier"),
        ("Properties", "DeletedReason", "TEXT", "nvarchar(300)"),
        ("Leads", "DeletedAt", "TEXT", "datetimeoffset"),
        ("Leads", "DeletedByUserId", "TEXT", "uniqueidentifier"),
        ("Leads", "DeletedReason", "TEXT", "nvarchar(300)"),
        // Who the workspace counts as a VIP customer: a mark an admin sets, because a campaign can be addressed to it.
        ("Leads", "IsVip", "INTEGER", "bit"),
        // The team a campaign was composed for, so a manager's send reaches their team's customers and no one else's.
        ("EmailCampaigns", "TeamId", "TEXT", "uniqueidentifier"),
        // The teams a campaign is addressed to, comma separated, empty for the whole workspace. A target, not a list
        // of people: who is on a team is read at the moment the send builds the list.
        ("EmailCampaigns", "AudienceTeamIds", "TEXT", "nvarchar(400)"),
        // Why a campaign ended the way it did, when the reason is not the send itself: the teams it was addressed to
        // that had been deleted or switched off before it went out.
        ("EmailCampaigns", "StatusReason", "TEXT", "nvarchar(300)"),
        ("Leads", "VipSince", "TEXT", "datetimeoffset"),
        // Who held an enquiry before the move that put it where it is, named at the time of the move. A database that
        // predates the column reads NULL on every old row, which is the truth: those moves were not recorded.
        ("LeadAssignments", "FromOwnerName", "TEXT", "nvarchar(160)"),
        // The same mark on a unit and on a project, so the campaign picker has a "best of" to start from.
        ("Properties", "IsVip", "INTEGER", "bit"),
        // The market category of a unit (apartment, land, administrative office...). Null on every unit that
        // existed before it, which is a real answer rather than a missing one.
        ("Properties", "Category", "TEXT", "nvarchar(40)"),
        // The developer as a record. The Projects.Developer text column stays where it is; this is the link.
        ("Projects", "DeveloperId", "TEXT", "uniqueidentifier"),
        ("Projects", "IsVip", "INTEGER", "bit"),
        ("AspNetUsers", "DeletedAt", "TEXT", "datetimeoffset"),
        ("AspNetUsers", "DeletedByUserId", "TEXT", "uniqueidentifier"),
        ("AspNetUsers", "DeletedReason", "TEXT", "nvarchar(300)"),
        ("ComponentPermissions", "UpdatedByUserId", "TEXT", "uniqueidentifier"),
        // The owner's password and when it last changed. Nullable on every owner who registered before the door existed,
        // which is every owner today: a null hash means "no password yet", not "no account".
        ("OwnerAccounts", "PasswordHash", "TEXT", "nvarchar(500)"),
        ("OwnerAccounts", "PasswordChangedAt", "TEXT", "datetimeoffset"),
        // The campaign composer: the line an inbox shows beside the subject, and the body as blocks. Both are null on
        // every campaign written before the composer existed, and those keep sending their raw HTML body.
        ("EmailCampaigns", "Preheader", "TEXT", "nvarchar(200)"),
        ("EmailCampaigns", "BlocksJson", "TEXT", "nvarchar(max)"),
        ("EmailCampaigns", "AudienceRole", "TEXT", "nvarchar(40)"),
        // Removing a workspace is a mark on the row, not a delete of it: the slug stops resolving and the console
        // lists it as deleted, and nothing inside it is touched.
        // The company's own mark, shown on its public page. Null on every workspace that has not uploaded one, so
        // nothing that reads the page today changes until somebody uploads a logo.
        ("Tenants", "LogoUrl", "TEXT", "nvarchar(600)"),
        // The company's published details. Empty on every workspace that has not filled them, and the public page omits
        // an empty one rather than printing a blank row.
        ("Tenants", "PublicPhone", "TEXT", "nvarchar(40)"),
        ("Tenants", "PublicEmail", "TEXT", "nvarchar(200)"),
        ("Tenants", "PublicAddress", "TEXT", "nvarchar(300)"),
        ("Tenants", "DeletedAt", "TEXT", "datetimeoffset"),
        ("Tenants", "DeletedByUserId", "TEXT", "uniqueidentifier"),
        // The team a person works in. Null on every account that existed before teams, which is a real answer: no
        // team means their own book and nothing else, and a workspace with no teams keeps behaving exactly as before.
        ("AspNetUsers", "TeamId", "TEXT", "uniqueidentifier"),
        // The platform page's blocks and their items carry a picture or a video, and a video carries the frame it
        // shows before it plays. The url itself stays in ImageUrl for a picture and VideoUrl for a video, so every
        // reader that already reads ImageUrl keeps working; null means the block or item has no media.
        ("SiteSections", "MediaType", "TEXT", "nvarchar(20)"),
        ("SiteSections", "VideoUrl", "TEXT", "nvarchar(600)"),
        ("SiteSections", "PosterUrl", "TEXT", "nvarchar(600)"),
        ("SectionItems", "MediaType", "TEXT", "nvarchar(20)"),
        ("SectionItems", "VideoUrl", "TEXT", "nvarchar(600)"),
        ("SectionItems", "PosterUrl", "TEXT", "nvarchar(600)")
    };

    // The developer records a project attaches to. A table of its own because two projects under one company have to
    // point at one row, which is what makes a developer filter mean something.
    private const string DevelopersSqlite = """
CREATE TABLE IF NOT EXISTS "Developers" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Developers" PRIMARY KEY,
    "TenantId" TEXT NOT NULL,
    "Slug" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "Description" TEXT NULL,
    "Website" TEXT NULL,
    "LogoUrl" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    "DeletedAt" TEXT NULL,
    "DeletedByUserId" TEXT NULL,
    "DeletedReason" TEXT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_Developers_TenantId_Slug" ON "Developers" ("TenantId", "Slug") WHERE "DeletedAt" IS NULL;
CREATE INDEX IF NOT EXISTS "IX_Projects_TenantId_DeveloperId" ON "Projects" ("TenantId", "DeveloperId");
CREATE INDEX IF NOT EXISTS "IX_Properties_TenantId_Category" ON "Properties" ("TenantId", "Category");
""";

    private const string DevelopersSqlServer = """
IF OBJECT_ID(N'[Developers]', N'U') IS NULL
BEGIN
    CREATE TABLE [Developers] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_Developers] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [Slug] nvarchar(160) NOT NULL,
        [Name] nvarchar(160) NOT NULL,
        [Description] nvarchar(2000) NULL,
        [Website] nvarchar(300) NULL,
        [LogoUrl] nvarchar(600) NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [UpdatedAt] datetimeoffset NOT NULL,
        [DeletedAt] datetimeoffset NULL,
        [DeletedByUserId] uniqueidentifier NULL,
        [DeletedReason] nvarchar(300) NULL
    );
    CREATE UNIQUE INDEX [IX_Developers_TenantId_Slug] ON [Developers] ([TenantId], [Slug]) WHERE [DeletedAt] IS NULL;
    CREATE INDEX [IX_Projects_TenantId_DeveloperId] ON [Projects] ([TenantId], [DeveloperId]);
    CREATE INDEX [IX_Properties_TenantId_Category] ON [Properties] ([TenantId], [Category]);
END
""";

    // The reset rows: one per attempt to get back into an account. Both scripts are idempotent, and the columns are
    // exactly what the entity in Domain/PasswordReset.cs declares, so a migration generated later describes this.
    private const string PasswordResetSqlite = """
CREATE TABLE IF NOT EXISTS "PasswordResetTokens" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PasswordResetTokens" PRIMARY KEY,
    "TenantId" TEXT NOT NULL,
    "UserId" TEXT NOT NULL,
    "TokenHash" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    "ExpiresAt" TEXT NOT NULL,
    "UsedAt" TEXT NULL,
    "SupersededAt" TEXT NULL,
    "Language" TEXT NULL,
    "CodeHash" TEXT NULL,
    "CodeExpiresAt" TEXT NULL,
    "CodeSentAt" TEXT NULL,
    "CodeSends" INTEGER NOT NULL DEFAULT 0,
    "CodeAttempts" INTEGER NOT NULL DEFAULT 0,
    "Phone" TEXT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_PasswordResetTokens_TokenHash" ON "PasswordResetTokens" ("TokenHash");
CREATE INDEX IF NOT EXISTS "IX_PasswordResetTokens_UserId_CreatedAt" ON "PasswordResetTokens" ("UserId", "CreatedAt");
""";

    private const string PasswordResetSqlServer = """
IF OBJECT_ID(N'[PasswordResetTokens]', N'U') IS NULL
BEGIN
    CREATE TABLE [PasswordResetTokens] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_PasswordResetTokens] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [UserId] uniqueidentifier NOT NULL,
        [TokenHash] nvarchar(64) NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [ExpiresAt] datetimeoffset NOT NULL,
        [UsedAt] datetimeoffset NULL,
        [SupersededAt] datetimeoffset NULL,
        [Language] nvarchar(8) NULL,
        [CodeHash] nvarchar(64) NULL,
        [CodeExpiresAt] datetimeoffset NULL,
        [CodeSentAt] datetimeoffset NULL,
        [CodeSends] int NOT NULL CONSTRAINT [DF_PasswordResetTokens_CodeSends] DEFAULT 0,
        [CodeAttempts] int NOT NULL CONSTRAINT [DF_PasswordResetTokens_CodeAttempts] DEFAULT 0,
        [Phone] nvarchar(24) NULL
    );
    CREATE UNIQUE INDEX [IX_PasswordResetTokens_TokenHash] ON [PasswordResetTokens] ([TokenHash]);
    CREATE INDEX [IX_PasswordResetTokens_UserId_CreatedAt] ON [PasswordResetTokens] ([UserId], [CreatedAt]);
END
""";

    // How an enquiry got to the desk it is on: one row per move, written by the routing rule and by every hand that
    // moved it after. A database created before this table existed gets it here, the same way as the ones below.
    private const string LeadAssignmentsSqlite = """
CREATE TABLE IF NOT EXISTS "LeadAssignments" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_LeadAssignments" PRIMARY KEY,
    "TenantId" TEXT NOT NULL,
    "LeadId" TEXT NOT NULL,
    "FromOwnerId" TEXT NULL,
    "FromOwnerName" TEXT NULL,
    "ToOwnerId" TEXT NULL,
    "ByUserId" TEXT NULL,
    "ByUserName" TEXT NOT NULL,
    "At" TEXT NOT NULL,
    "Reason" TEXT NOT NULL,
    CONSTRAINT "FK_LeadAssignments_Leads_LeadId" FOREIGN KEY ("LeadId") REFERENCES "Leads" ("Id") ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS "IX_LeadAssignments_LeadId_At" ON "LeadAssignments" ("LeadId", "At");
""";

    private const string LeadAssignmentsSqlServer = """
IF OBJECT_ID(N'[LeadAssignments]', N'U') IS NULL
BEGIN
    CREATE TABLE [LeadAssignments] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_LeadAssignments] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [LeadId] uniqueidentifier NOT NULL,
        [FromOwnerId] uniqueidentifier NULL,
        [FromOwnerName] nvarchar(160) NULL,
        [ToOwnerId] uniqueidentifier NULL,
        [ByUserId] uniqueidentifier NULL,
        [ByUserName] nvarchar(160) NOT NULL,
        [At] datetimeoffset NOT NULL,
        [Reason] nvarchar(200) NOT NULL,
        CONSTRAINT [FK_LeadAssignments_Leads_LeadId] FOREIGN KEY ([LeadId]) REFERENCES [Leads] ([Id]) ON DELETE CASCADE
    );
    CREATE INDEX [IX_LeadAssignments_LeadId_At] ON [LeadAssignments] ([LeadId], [At]);
END
""";

    // Whole tables that a database created before them does not have. Both scripts are idempotent.
    // Teams: the record, its one manager, and nothing on the person beyond the TeamId column above.
    private const string TeamsSqlite = """
CREATE TABLE IF NOT EXISTS "Teams" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Teams" PRIMARY KEY,
    "TenantId" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "ManagerUserId" TEXT NULL,
    "IsActive" INTEGER NOT NULL DEFAULT 1,
    "CreatedAt" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    "DeletedAt" TEXT NULL,
    "DeletedByUserId" TEXT NULL,
    "DeletedReason" TEXT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_Teams_TenantId_Name" ON "Teams" ("TenantId", "Name") WHERE "DeletedAt" IS NULL;
CREATE UNIQUE INDEX IF NOT EXISTS "IX_Teams_TenantId_ManagerUserId" ON "Teams" ("TenantId", "ManagerUserId") WHERE "ManagerUserId" IS NOT NULL AND "DeletedAt" IS NULL;
CREATE INDEX IF NOT EXISTS "IX_AspNetUsers_TeamId" ON "AspNetUsers" ("TeamId");
""";

    private const string TeamsSqlServer = """
IF OBJECT_ID(N'[Teams]', N'U') IS NULL
BEGIN
    CREATE TABLE [Teams] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_Teams] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [Name] nvarchar(120) NOT NULL,
        [ManagerUserId] uniqueidentifier NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_Teams_IsActive] DEFAULT 1,
        [CreatedAt] datetimeoffset NOT NULL,
        [UpdatedAt] datetimeoffset NOT NULL,
        [DeletedAt] datetimeoffset NULL,
        [DeletedByUserId] uniqueidentifier NULL,
        [DeletedReason] nvarchar(300) NULL
    );
    CREATE UNIQUE INDEX [IX_Teams_TenantId_Name] ON [Teams] ([TenantId], [Name]) WHERE [DeletedAt] IS NULL;
    CREATE UNIQUE INDEX [IX_Teams_TenantId_ManagerUserId] ON [Teams] ([TenantId], [ManagerUserId]) WHERE [ManagerUserId] IS NOT NULL AND [DeletedAt] IS NULL;
    CREATE INDEX [IX_AspNetUsers_TeamId] ON [AspNetUsers] ([TeamId]);
END
""";


    // Getting back into an owner's account: its own table, because the workspace reset row is tenant-scoped and an owner
    // has no workspace. Same rules as that one: the raw token exists only in the mail, the row keeps its hash, one use.
    private const string OwnerResetSqlite = """
CREATE TABLE IF NOT EXISTS "OwnerPasswordResetTokens" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_OwnerPasswordResetTokens" PRIMARY KEY,
    "OwnerAccountId" TEXT NOT NULL,
    "TokenHash" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    "ExpiresAt" TEXT NOT NULL,
    "UsedAt" TEXT NULL,
    "SupersededAt" TEXT NULL,
    "Language" TEXT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_OwnerPasswordResetTokens_TokenHash" ON "OwnerPasswordResetTokens" ("TokenHash");
CREATE INDEX IF NOT EXISTS "IX_OwnerPasswordResetTokens_OwnerAccountId_CreatedAt" ON "OwnerPasswordResetTokens" ("OwnerAccountId", "CreatedAt");
""";

    private const string OwnerResetSqlServer = """
IF OBJECT_ID(N'[OwnerPasswordResetTokens]', N'U') IS NULL
BEGIN
    CREATE TABLE [OwnerPasswordResetTokens] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_OwnerPasswordResetTokens] PRIMARY KEY,
        [OwnerAccountId] uniqueidentifier NOT NULL,
        [TokenHash] nvarchar(64) NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [ExpiresAt] datetimeoffset NOT NULL,
        [UsedAt] datetimeoffset NULL,
        [SupersededAt] datetimeoffset NULL,
        [Language] nvarchar(8) NULL
    );
    CREATE UNIQUE INDEX [IX_OwnerPasswordResetTokens_TokenHash] ON [OwnerPasswordResetTokens] ([TokenHash]);
    CREATE INDEX [IX_OwnerPasswordResetTokens_OwnerAccountId_CreatedAt] ON [OwnerPasswordResetTokens] ([OwnerAccountId], [CreatedAt]);
END
""";

    private const string ViewingsSqlite = """
CREATE TABLE IF NOT EXISTS "Viewings" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Viewings" PRIMARY KEY,
    "TenantId" TEXT NOT NULL,
    "PropertyId" TEXT NOT NULL,
    "LeadId" TEXT NULL,
    "Name" TEXT NOT NULL,
    "Email" TEXT NOT NULL,
    "Phone" TEXT NULL,
    "Notes" TEXT NULL,
    "StartsAt" TEXT NOT NULL,
    "DurationMinutes" INTEGER NOT NULL,
    "Status" TEXT NOT NULL,
    "OwnerId" TEXT NULL,
    "StatusReason" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    "DecidedAt" TEXT NULL,
    CONSTRAINT "FK_Viewings_Properties_PropertyId" FOREIGN KEY ("PropertyId") REFERENCES "Properties" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_Viewings_Leads_LeadId" FOREIGN KEY ("LeadId") REFERENCES "Leads" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_Viewings_AspNetUsers_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "AspNetUsers" ("Id") ON DELETE SET NULL
);
CREATE INDEX IF NOT EXISTS "IX_Viewings_StartsAt" ON "Viewings" ("StartsAt");
CREATE INDEX IF NOT EXISTS "IX_Viewings_OwnerId_StartsAt" ON "Viewings" ("OwnerId", "StartsAt");
CREATE INDEX IF NOT EXISTS "IX_Viewings_PropertyId_StartsAt" ON "Viewings" ("PropertyId", "StartsAt");
""";

    private const string ViewingsSqlServer = """
IF OBJECT_ID(N'[Viewings]', N'U') IS NULL
BEGIN
    CREATE TABLE [Viewings] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_Viewings] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [PropertyId] uniqueidentifier NOT NULL,
        [LeadId] uniqueidentifier NULL,
        [Name] nvarchar(160) NOT NULL,
        [Email] nvarchar(320) NOT NULL,
        [Phone] nvarchar(40) NULL,
        [Notes] nvarchar(4000) NULL,
        [StartsAt] datetimeoffset NOT NULL,
        [DurationMinutes] int NOT NULL,
        [Status] nvarchar(16) NOT NULL,
        [OwnerId] uniqueidentifier NULL,
        [StatusReason] nvarchar(300) NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [DecidedAt] datetimeoffset NULL,
        CONSTRAINT [FK_Viewings_Properties_PropertyId] FOREIGN KEY ([PropertyId]) REFERENCES [Properties] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_Viewings_Leads_LeadId] FOREIGN KEY ([LeadId]) REFERENCES [Leads] ([Id]) ON DELETE SET NULL,
        CONSTRAINT [FK_Viewings_AspNetUsers_OwnerId] FOREIGN KEY ([OwnerId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE SET NULL
    );
    CREATE INDEX [IX_Viewings_StartsAt] ON [Viewings] ([StartsAt]);
    CREATE INDEX [IX_Viewings_OwnerId_StartsAt] ON [Viewings] ([OwnerId], [StartsAt]);
    CREATE INDEX [IX_Viewings_PropertyId_StartsAt] ON [Viewings] ([PropertyId], [StartsAt]);
END
""";

    // Contracts: the record, the workspace's own wording, and the frozen render of it. Additive: a database created
    // before this feature has none of the three tables and gets them here, before anything reads one.
    private const string ContractsSqlite = """
CREATE TABLE IF NOT EXISTS "Contracts" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Contracts" PRIMARY KEY,
    "TenantId" TEXT NOT NULL,
    "ReferenceNumber" TEXT NOT NULL,
    "Type" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "PropertyId" TEXT NOT NULL,
    "LeadId" TEXT NULL,
    "SellerName" TEXT NOT NULL,
    "SellerIdentifier" TEXT NULL,
    "SellerAddress" TEXT NULL,
    "SellerRepresentative" TEXT NULL,
    "BuyerName" TEXT NOT NULL,
    "BuyerIdentifier" TEXT NULL,
    "BuyerAddress" TEXT NULL,
    "BuyerPhone" TEXT NULL,
    "TotalAmount" TEXT NOT NULL,
    "Currency" TEXT NOT NULL,
    "DepositAmount" TEXT NULL,
    "InstallmentCount" INTEGER NULL,
    "InstallmentAmount" TEXT NULL,
    "PaymentTerms" TEXT NULL,
    "IssueDate" TEXT NOT NULL,
    "StartDate" TEXT NULL,
    "EndDate" TEXT NULL,
    "Version" INTEGER NOT NULL,
    "OwnerId" TEXT NULL,
    "CreatedByUserId" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    "DeletedAt" TEXT NULL,
    "DeletedByUserId" TEXT NULL,
    "DeletedReason" TEXT NULL,
    CONSTRAINT "FK_Contracts_Properties_PropertyId" FOREIGN KEY ("PropertyId") REFERENCES "Properties" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Contracts_Leads_LeadId" FOREIGN KEY ("LeadId") REFERENCES "Leads" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_Contracts_AspNetUsers_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "AspNetUsers" ("Id") ON DELETE SET NULL,
    CONSTRAINT "FK_Contracts_AspNetUsers_CreatedByUserId" FOREIGN KEY ("CreatedByUserId") REFERENCES "AspNetUsers" ("Id") ON DELETE RESTRICT
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_Contracts_TenantId_ReferenceNumber" ON "Contracts" ("TenantId", "ReferenceNumber") WHERE "DeletedAt" IS NULL;
CREATE INDEX IF NOT EXISTS "IX_Contracts_TenantId_Status" ON "Contracts" ("TenantId", "Status");
CREATE INDEX IF NOT EXISTS "IX_Contracts_OwnerId_Status" ON "Contracts" ("OwnerId", "Status");
CREATE INDEX IF NOT EXISTS "IX_Contracts_IssueDate" ON "Contracts" ("IssueDate");
CREATE TABLE IF NOT EXISTS "ContractTemplates" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ContractTemplates" PRIMARY KEY,
    "TenantId" TEXT NOT NULL,
    "Type" TEXT NOT NULL DEFAULT 'Sale',
    "LanguageCode" TEXT NOT NULL,
    "Body" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    "UpdatedByUserId" TEXT NULL
);
-- The unique index on (TenantId, Type, LanguageCode) is created by EnsureContractTemplateTypeAsync, which first
-- makes sure the column is there: a database that already has this table has no Type yet, and an index over a column
-- that does not exist would fail the whole script.
CREATE TABLE IF NOT EXISTS "ContractDocuments" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ContractDocuments" PRIMARY KEY,
    "TenantId" TEXT NOT NULL,
    "ContractId" TEXT NOT NULL,
    "LanguageCode" TEXT NOT NULL,
    "Direction" TEXT NOT NULL,
    "ContractVersion" INTEGER NOT NULL,
    "Title" TEXT NOT NULL,
    "Body" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    "CreatedByUserId" TEXT NULL,
    CONSTRAINT "FK_ContractDocuments_Contracts_ContractId" FOREIGN KEY ("ContractId") REFERENCES "Contracts" ("Id") ON DELETE CASCADE
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_ContractDocuments_TenantId_ContractId_LanguageCode_ContractVersion"
    ON "ContractDocuments" ("TenantId", "ContractId", "LanguageCode", "ContractVersion");
CREATE INDEX IF NOT EXISTS "IX_ContractDocuments_ContractId" ON "ContractDocuments" ("ContractId");
""";

    private const string ContractsSqlServer = """
IF OBJECT_ID(N'[Contracts]', N'U') IS NULL
BEGIN
    CREATE TABLE [Contracts] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_Contracts] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [ReferenceNumber] nvarchar(40) NOT NULL,
        [Type] nvarchar(16) NOT NULL,
        [Status] nvarchar(16) NOT NULL,
        [PropertyId] uniqueidentifier NOT NULL,
        [LeadId] uniqueidentifier NULL,
        [SellerName] nvarchar(200) NOT NULL,
        [SellerIdentifier] nvarchar(120) NULL,
        [SellerAddress] nvarchar(300) NULL,
        [SellerRepresentative] nvarchar(200) NULL,
        [BuyerName] nvarchar(200) NOT NULL,
        [BuyerIdentifier] nvarchar(120) NULL,
        [BuyerAddress] nvarchar(300) NULL,
        [BuyerPhone] nvarchar(40) NULL,
        [TotalAmount] decimal(18,2) NOT NULL,
        [Currency] nvarchar(8) NOT NULL,
        [DepositAmount] decimal(18,2) NULL,
        [InstallmentCount] int NULL,
        [InstallmentAmount] decimal(18,2) NULL,
        [PaymentTerms] nvarchar(2000) NULL,
        [IssueDate] date NOT NULL,
        [StartDate] date NULL,
        [EndDate] date NULL,
        [Version] int NOT NULL,
        [OwnerId] uniqueidentifier NULL,
        [CreatedByUserId] uniqueidentifier NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [UpdatedAt] datetimeoffset NOT NULL,
        [DeletedAt] datetimeoffset NULL,
        [DeletedByUserId] uniqueidentifier NULL,
        [DeletedReason] nvarchar(300) NULL,
        CONSTRAINT [FK_Contracts_Properties_PropertyId] FOREIGN KEY ([PropertyId]) REFERENCES [Properties] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_Contracts_Leads_LeadId] FOREIGN KEY ([LeadId]) REFERENCES [Leads] ([Id]) ON DELETE SET NULL,
        CONSTRAINT [FK_Contracts_AspNetUsers_OwnerId] FOREIGN KEY ([OwnerId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE SET NULL,
        CONSTRAINT [FK_Contracts_AspNetUsers_CreatedByUserId] FOREIGN KEY ([CreatedByUserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE NO ACTION
    );
    CREATE UNIQUE INDEX [IX_Contracts_TenantId_ReferenceNumber] ON [Contracts] ([TenantId], [ReferenceNumber]) WHERE [DeletedAt] IS NULL;
    CREATE INDEX [IX_Contracts_TenantId_Status] ON [Contracts] ([TenantId], [Status]);
    CREATE INDEX [IX_Contracts_OwnerId_Status] ON [Contracts] ([OwnerId], [Status]);
    CREATE INDEX [IX_Contracts_IssueDate] ON [Contracts] ([IssueDate]);
END
IF OBJECT_ID(N'[ContractTemplates]', N'U') IS NULL
BEGIN
    CREATE TABLE [ContractTemplates] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_ContractTemplates] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [Type] nvarchar(16) NOT NULL CONSTRAINT [DF_ContractTemplates_Type] DEFAULT 'Sale',
        [LanguageCode] nvarchar(8) NOT NULL,
        [Body] nvarchar(max) NOT NULL,
        [UpdatedAt] datetimeoffset NOT NULL,
        [UpdatedByUserId] uniqueidentifier NULL
    );
    -- The unique index on (TenantId, Type, LanguageCode) is created by EnsureContractTemplateTypeAsync, which first
    -- makes sure the column is there: a database that already has this table has no Type yet.
END
IF OBJECT_ID(N'[ContractDocuments]', N'U') IS NULL
BEGIN
    CREATE TABLE [ContractDocuments] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_ContractDocuments] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [ContractId] uniqueidentifier NOT NULL,
        [LanguageCode] nvarchar(8) NOT NULL,
        [Direction] nvarchar(3) NOT NULL,
        [ContractVersion] int NOT NULL,
        [Title] nvarchar(240) NOT NULL,
        [Body] nvarchar(max) NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [CreatedByUserId] uniqueidentifier NULL,
        CONSTRAINT [FK_ContractDocuments_Contracts_ContractId] FOREIGN KEY ([ContractId]) REFERENCES [Contracts] ([Id]) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX [IX_ContractDocuments_TenantId_ContractId_LanguageCode_ContractVersion]
        ON [ContractDocuments] ([TenantId], [ContractId], [LanguageCode], [ContractVersion]);
    CREATE INDEX [IX_ContractDocuments_ContractId] ON [ContractDocuments] ([ContractId]);
END
""";

    /// <summary>
    /// A workspace keeps one contract body per type as well as per language, so a rent contract prints the rent wording
    /// and a commercial lease prints its own. A database that predates the column holds one row per language, written
    /// for a sale: those rows are stamped Sale rather than left null, which no enum can read, and the unique index
    /// that made a language unique is replaced by the one that makes a type and a language unique.
    /// </summary>
    private static async Task EnsureContractTemplateTypeAsync(AppDbContext db, bool sqlite, ILogger logger,
        CancellationToken ct)
    {
        var hasColumn = sqlite
            ? await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_table_info('ContractTemplates') WHERE name = 'Type'")
                .SingleAsync(ct) > 0
            : await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.columns WHERE object_id = OBJECT_ID('ContractTemplates') AND name = 'Type'")
                .SingleAsync(ct) > 0;

        if (!hasColumn)
        {
            var add = sqlite
                ? "ALTER TABLE \"ContractTemplates\" ADD COLUMN \"Type\" TEXT NOT NULL DEFAULT 'Sale'"
                : "ALTER TABLE [ContractTemplates] ADD [Type] nvarchar(16) NOT NULL CONSTRAINT [DF_ContractTemplates_Type] DEFAULT 'Sale'";
#pragma warning disable EF1002 // the statement is a compile-time constant, never user input
            await db.Database.ExecuteSqlRawAsync(add, ct);
#pragma warning restore EF1002
            logger.LogInformation("Schema patch applied: ContractTemplates.Type");
        }

        var settle = sqlite
            ? "UPDATE \"ContractTemplates\" SET \"Type\" = 'Sale' WHERE \"Type\" IS NULL OR \"Type\" = ''"
            : "UPDATE [ContractTemplates] SET [Type] = 'Sale' WHERE [Type] IS NULL OR [Type] = ''";
#pragma warning disable EF1002 // the statement is a compile-time constant, never user input
        await db.Database.ExecuteSqlRawAsync(settle, ct);

        var oldIndex = sqlite
            ? "DROP INDEX IF EXISTS \"IX_ContractTemplates_TenantId_LanguageCode\""
            : "DROP INDEX IF EXISTS [IX_ContractTemplates_TenantId_LanguageCode] ON [ContractTemplates]";
        await db.Database.ExecuteSqlRawAsync(oldIndex, ct);
#pragma warning restore EF1002

        var indexExists = sqlite
            ? await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'index' AND name = 'IX_ContractTemplates_TenantId_Type_LanguageCode'")
                .SingleAsync(ct) > 0
            : await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.indexes WHERE name = 'IX_ContractTemplates_TenantId_Type_LanguageCode' AND object_id = OBJECT_ID('ContractTemplates')")
                .SingleAsync(ct) > 0;

        if (indexExists) return;

        var create = sqlite
            ? "CREATE UNIQUE INDEX \"IX_ContractTemplates_TenantId_Type_LanguageCode\" ON \"ContractTemplates\" (\"TenantId\", \"Type\", \"LanguageCode\")"
            : "CREATE UNIQUE INDEX [IX_ContractTemplates_TenantId_Type_LanguageCode] ON [ContractTemplates] ([TenantId], [Type], [LanguageCode])";
#pragma warning disable EF1002 // the statement is a compile-time constant, never user input
        await db.Database.ExecuteSqlRawAsync(create, ct);
#pragma warning restore EF1002
        logger.LogInformation("Schema patch applied: unique contract template index by type and language");
    }

    /// <summary>
    /// The additive columns this class creates, for the coverage test that keeps the model and these patches in step.
    /// A column the model has, the migrations do not create and this list does not add is a database that fails every
    /// query on its table once it is deployed to the provider that runs migrations.
    /// </summary>
    public static IReadOnlyList<(string Table, string Column, string SqliteType, string SqlServerType)> AdditiveColumns => Columns;

    /// <summary>
    /// The whole tables the SQL in this file creates, for the same coverage test: a table the model declares and the
    /// migrations do not create has to be declared here, or the test cannot tell it apart from an oversight.
    /// </summary>
    public static IReadOnlyList<string> CreatedTables { get; } = new[]
    {
        "ContractDocuments", "ContractTemplates", "Contracts", "Developers", "LeadAssignments",
        "OwnerPasswordResetTokens", "PasswordResetTokens", "Teams", "Viewings",
    };

    public static async Task ApplyAsync(AppDbContext db, ILogger logger, CancellationToken ct = default)
    {
        var sqlite = db.Database.IsSqlite();
        var sqlServer = db.Database.IsSqlServer();
        if (!sqlite && !sqlServer) return;

#pragma warning disable EF1002 // table and column names are compile-time constants from the list above, never user input
        foreach (var (table, column, sqliteType, sqlServerType) in Columns)
        {
            var exists = sqlite
                ? await db.Database
                    .SqlQueryRaw<int>($"SELECT COUNT(*) AS Value FROM pragma_table_info('{table}') WHERE name = '{column}'")
                    .SingleAsync(ct) > 0
                : await db.Database
                    .SqlQueryRaw<int>($"SELECT COUNT(*) AS Value FROM sys.columns WHERE object_id = OBJECT_ID('{table}') AND name = '{column}'")
                    .SingleAsync(ct) > 0;

            if (exists) continue;

            // A flag column is read back as a bool, which cannot be null, so it arrives with a value rather than as
            // NULL: every row that was already there reads as "not marked" instead of failing the query.
            var isFlag = sqliteType == "INTEGER" && sqlServerType == "bit";
            var ddl = isFlag
                ? (sqlite
                    ? $"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {sqliteType} NOT NULL DEFAULT 0"
                    : $"ALTER TABLE [{table}] ADD [{column}] {sqlServerType} NOT NULL DEFAULT 0")
                : (sqlite
                    ? $"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {sqliteType} NULL"
                    : $"ALTER TABLE [{table}] ADD [{column}] {sqlServerType} NULL");

            await db.Database.ExecuteSqlRawAsync(ddl, ct);
            logger.LogInformation("Schema patch applied: {Table}.{Column}", table, column);
        }
#pragma warning restore EF1002

        // A database that took the flag columns before this default existed still has NULLs in them; settle them here,
        // which costs one statement per table and changes nothing on a database that is already correct.
        foreach (var table in new[] { "Leads", "Properties", "Projects" })
        {
            var settle = sqlite
                ? $"UPDATE \"{table}\" SET \"IsVip\" = 0 WHERE \"IsVip\" IS NULL"
                : $"UPDATE [{table}] SET [IsVip] = 0 WHERE [IsVip] IS NULL";
#pragma warning disable EF1002 // table names are compile-time constants, never user input
            await db.Database.ExecuteSqlRawAsync(settle, ct);
#pragma warning restore EF1002
        }

        if (sqlite)
        {
            await db.Database.ExecuteSqlRawAsync(ViewingsSqlite, ct);
            await db.Database.ExecuteSqlRawAsync(ContractsSqlite, ct);
            await db.Database.ExecuteSqlRawAsync(DevelopersSqlite, ct);
            await db.Database.ExecuteSqlRawAsync(TeamsSqlite, ct);
            await db.Database.ExecuteSqlRawAsync(LeadAssignmentsSqlite, ct);
            await db.Database.ExecuteSqlRawAsync(PasswordResetSqlite, ct);
            await db.Database.ExecuteSqlRawAsync(OwnerResetSqlite, ct);
        }
        else if (sqlServer)
        {
            await db.Database.ExecuteSqlRawAsync(ViewingsSqlServer, ct);
            await db.Database.ExecuteSqlRawAsync(ContractsSqlServer, ct);
            await db.Database.ExecuteSqlRawAsync(DevelopersSqlServer, ct);
            await db.Database.ExecuteSqlRawAsync(TeamsSqlServer, ct);
            await db.Database.ExecuteSqlRawAsync(LeadAssignmentsSqlServer, ct);
            await db.Database.ExecuteSqlRawAsync(PasswordResetSqlServer, ct);
            await db.Database.ExecuteSqlRawAsync(OwnerResetSqlServer, ct);
        }

        // Indexes a database created before the model changed still carries in their old shape. Nothing drops a
        // constraint because the model stopped declaring it, so the repair lives here, next to the tables it guards.
        await RepairStaleUniqueIndexesAsync(db, sqlite, logger, ct);

        await EnsureContractTemplateTypeAsync(db, sqlite, logger, ct);

        // One advisor cannot hold two live appointments in the same slot. The index is the guarantee; the booking
        // endpoint's check before the write only exists to give the public form a good message when it wins the race.
        // A database that booked two people into one slot before the index existed would fail to create it, so the
        // duplicates are settled first: the earliest booking keeps the slot and the later ones are cancelled, never
        // deleted, and the count is logged at Warning so the workspace can see it happened.
        var duplicates = sqlite
            ? "UPDATE \"Viewings\" SET \"Status\" = 'Cancelled', \"StatusReason\" = 'Duplicate slot: another booking already held this advisor at this time' "
              + "WHERE \"Id\" IN (SELECT \"Id\" FROM (SELECT \"Id\", ROW_NUMBER() OVER (PARTITION BY \"TenantId\", \"OwnerId\", \"StartsAt\" ORDER BY \"CreatedAt\", \"Id\") AS \"Row\" "
              + "FROM \"Viewings\" WHERE \"OwnerId\" IS NOT NULL AND \"Status\" <> 'Cancelled') WHERE \"Row\" > 1)"
            : "UPDATE [Viewings] SET [Status] = 'Cancelled', [StatusReason] = 'Duplicate slot: another booking already held this advisor at this time' "
              + "WHERE [Id] IN (SELECT [Id] FROM (SELECT [Id], ROW_NUMBER() OVER (PARTITION BY [TenantId], [OwnerId], [StartsAt] ORDER BY [CreatedAt], [Id]) AS [Row] "
              + "FROM [Viewings] WHERE [OwnerId] IS NOT NULL AND [Status] <> 'Cancelled') AS ranked WHERE [Row] > 1)";

#pragma warning disable EF1002 // both statements are compile-time constants, never user input
        var cancelled = await db.Database.ExecuteSqlRawAsync(duplicates, ct);
        if (cancelled > 0)
            logger.LogWarning("Viewing slots: cancelled {Count} duplicate appointment(s) so one advisor holds one slot. They are kept, not deleted.", cancelled);

        var slotIndexExists = sqlite
            ? await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'index' AND name = 'IX_Viewings_Owner_Slot'")
                .SingleAsync(ct) > 0
            : await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.indexes WHERE name = 'IX_Viewings_Owner_Slot' AND object_id = OBJECT_ID('Viewings')")
                .SingleAsync(ct) > 0;

        if (!slotIndexExists)
        {
            var create = sqlite
                ? "CREATE UNIQUE INDEX \"IX_Viewings_Owner_Slot\" ON \"Viewings\" (\"TenantId\", \"OwnerId\", \"StartsAt\") WHERE \"OwnerId\" IS NOT NULL AND \"Status\" <> 'Cancelled'"
                : "CREATE UNIQUE INDEX [IX_Viewings_Owner_Slot] ON [Viewings] ([TenantId], [OwnerId], [StartsAt]) WHERE [OwnerId] IS NOT NULL AND [Status] <> 'Cancelled'";
            await db.Database.ExecuteSqlRawAsync(create, ct);
            logger.LogInformation("Schema patch applied: unique viewing slot index IX_Viewings_Owner_Slot");
        }
#pragma warning restore EF1002
    }

    /// <summary>
    /// Unique indexes that outlive the rule they enforced. A team's manager used to be unique in a workspace and a
    /// team's name still had to be unique even among deleted teams; the model now says a manager may hold more than one
    /// team and that a deleted team's name is free again, but a database created before that keeps the stricter index
    /// and the write fails with a 500 no screen explains. Each entry here is dropped and recreated in the shape the
    /// model declares, and the whole method is a no-op on a database that already has it.
    ///
    /// Dropping an index cannot fail. Creating the filtered unique one cannot fail either: the unfiltered unique index
    /// it replaces was stricter, so no live duplicate can exist to reject. That is why this needs no cleanup step.
    /// </summary>
    private static async Task RepairStaleUniqueIndexesAsync(AppDbContext db, bool sqlite, ILogger logger, CancellationToken ct)
    {
        // Index, table, unique, filtered by DeletedAt.
        var wanted = new (string Index, string Table, bool Unique, bool Filtered)[]
        {
            ("IX_Teams_TenantId_ManagerUserId", "Teams", true, true),
            ("IX_Teams_TenantId_Name", "Teams", true, true),
            ("IX_Developers_TenantId_Slug", "Developers", true, true)
        };

#pragma warning disable EF1002 // every name below is a compile-time constant, never user input
        foreach (var (index, table, unique, filtered) in wanted)
        {
            // The shape is read from the index's own definition rather than from a flag: two indexes can both be unique
            // and both be partial and still enforce different rules, which is exactly the case here (the old one filters
            // on the manager being set, the right one on the team not being deleted).
            var definitions = sqlite
                ? await db.Database
                    .SqlQueryRaw<string>($"SELECT COALESCE(sql, '') AS Value FROM sqlite_master WHERE type = 'index' AND name = '{index}'")
                    .ToListAsync(ct)
                : await db.Database
                    .SqlQueryRaw<string>($"SELECT CASE WHEN is_unique = 1 THEN 'UNIQUE ' ELSE '' END + ISNULL(filter_definition, '') AS Value FROM sys.indexes WHERE name = '{index}' AND object_id = OBJECT_ID('{table}')")
                    .ToListAsync(ct);

            var definition = definitions.FirstOrDefault();
            var present = definition is not null;
            var correct = present
                && definition!.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) == unique
                && definition.Contains("DeletedAt", StringComparison.OrdinalIgnoreCase) == filtered;

            if (correct) continue;

            if (present)
            {
                var drop = sqlite ? $"DROP INDEX \"{index}\"" : $"DROP INDEX [{index}] ON [{table}]";
                await db.Database.ExecuteSqlRawAsync(drop, ct);
            }

            var columns = index == "IX_Teams_TenantId_ManagerUserId"
                ? (sqlite ? "\"TenantId\", \"ManagerUserId\"" : "[TenantId], [ManagerUserId]")
                : index == "IX_Teams_TenantId_Name"
                    ? (sqlite ? "\"TenantId\", \"Name\"" : "[TenantId], [Name]")
                    : (sqlite ? "\"TenantId\", \"Slug\"" : "[TenantId], [Slug]");
            var filter = !filtered
                ? string.Empty
                : index == "IX_Teams_TenantId_ManagerUserId"
                    ? (sqlite ? " WHERE \"ManagerUserId\" IS NOT NULL AND \"DeletedAt\" IS NULL"
                              : " WHERE [ManagerUserId] IS NOT NULL AND [DeletedAt] IS NULL")
                    : (sqlite ? " WHERE \"DeletedAt\" IS NULL" : " WHERE [DeletedAt] IS NULL");
            var create = sqlite
                ? $"CREATE {(unique ? "UNIQUE " : "")}INDEX \"{index}\" ON \"{table}\" ({columns}){filter}"
                : $"CREATE {(unique ? "UNIQUE " : "")}INDEX [{index}] ON [{table}] ({columns}){filter}";
            await db.Database.ExecuteSqlRawAsync(create, ct);

            logger.LogInformation("Schema patch applied: {Index} rebuilt as {Shape}",
                index, unique ? (filtered ? "unique over live rows" : "unique") : "non-unique");
        }
#pragma warning restore EF1002
    }

}
