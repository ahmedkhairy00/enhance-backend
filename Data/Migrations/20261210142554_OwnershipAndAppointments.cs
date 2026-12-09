using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Enhance.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class OwnershipAndAppointments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {


            migrationBuilder.AddColumn<string>(
                name: "LicenceAuthority",
                table: "Tenants",
                type: "nvarchar(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LicenceNumber",
                table: "Tenants",
                type: "nvarchar(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LicenceVerifiedAt",
                table: "Tenants",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LicenceVerifiedByUserId",
                table: "Tenants",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LicenceVerifiedNote",
                table: "Tenants",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);


            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PriceChangedAt",
                table: "Properties",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "UnitId",
                table: "Properties",
                type: "uniqueidentifier",
                nullable: true);



            migrationBuilder.CreateTable(
                name: "OwnerAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FullName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Email = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    Phone = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    NationalId = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    VerifiedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    VerifiedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    VerificationNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DeletedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DeletedReason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnerAccounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OwnerDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Kind = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    StorageKey = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    OriginalFileName = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    UploadedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReviewedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReviewNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnerDocuments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OwnerDocuments_OwnerAccounts_OwnerAccountId",
                        column: x => x.OwnerAccountId,
                        principalTable: "OwnerAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OwnerUnits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Building = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    UnitNumber = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    Address = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    City = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    District = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    DedupKey = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    IdentitySource = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    AreaSqm = table.Column<double>(type: "float", nullable: false),
                    Floor = table.Column<int>(type: "int", nullable: true),
                    Bedrooms = table.Column<int>(type: "int", nullable: true),
                    Bathrooms = table.Column<int>(type: "int", nullable: true),
                    Type = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    AskingPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(8)", maxLength: 8, nullable: false),
                    PriceChangedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DeletedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DeletedReason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnerUnits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OwnerUnits_OwnerAccounts_OwnerAccountId",
                        column: x => x.OwnerAccountId,
                        principalTable: "OwnerAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UnitAppointments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BrokerUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Mode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: false),
                    CommissionPercent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    LeadSplitPercent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    ApprovedByOwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitAppointments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UnitAppointments_AspNetUsers_BrokerUserId",
                        column: x => x.BrokerUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UnitAppointments_OwnerUnits_UnitId",
                        column: x => x.UnitId,
                        principalTable: "OwnerUnits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UnitAppointments_Tenants_CompanyTenantId",
                        column: x => x.CompanyTenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UnitPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StorageKey = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    OriginalFileName = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Width = table.Column<int>(type: "int", nullable: true),
                    Height = table.Column<int>(type: "int", nullable: true),
                    Lqip = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    IsCover = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitPhotos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UnitPhotos_OwnerUnits_UnitId",
                        column: x => x.UnitId,
                        principalTable: "OwnerUnits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UnitPriceChangeRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedByTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProposedPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DecidedByOwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitPriceChangeRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UnitPriceChangeRequests_AspNetUsers_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UnitPriceChangeRequests_OwnerUnits_UnitId",
                        column: x => x.UnitId,
                        principalTable: "OwnerUnits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_UnitPriceChangeRequests_Tenants_RequestedByTenantId",
                        column: x => x.RequestedByTenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UnitPriceEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Price = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(8)", maxLength: 8, nullable: false),
                    Source = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    PriceChangeRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RecordedByOwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RecordedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitPriceEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UnitPriceEvents_OwnerUnits_UnitId",
                        column: x => x.UnitId,
                        principalTable: "OwnerUnits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AppointmentDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AppointmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Actor = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ActorOwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ActorTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IpAddress = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    UserAgent = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppointmentDecisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppointmentDecisions_UnitAppointments_AppointmentId",
                        column: x => x.AppointmentId,
                        principalTable: "UnitAppointments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UnitEnquiries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AppointmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    BuyerName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    BuyerPhone = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    BuyerEmail = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                    BuyerKey = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    IsFirstForBuyer = table.Column<bool>(type: "bit", nullable: false),
                    LeadOwnerTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RegisteredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitEnquiries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UnitEnquiries_OwnerUnits_UnitId",
                        column: x => x.UnitId,
                        principalTable: "OwnerUnits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_UnitEnquiries_UnitAppointments_AppointmentId",
                        column: x => x.AppointmentId,
                        principalTable: "UnitAppointments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "UnitDiscountOffers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Percentage = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    ReferencePrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(8)", maxLength: 8, nullable: false),
                    UnitEnquiryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    WithdrawnAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitDiscountOffers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UnitDiscountOffers_OwnerUnits_UnitId",
                        column: x => x.UnitId,
                        principalTable: "OwnerUnits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_UnitDiscountOffers_UnitEnquiries_UnitEnquiryId",
                        column: x => x.UnitEnquiryId,
                        principalTable: "UnitEnquiries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });


            migrationBuilder.CreateIndex(
                name: "IX_Properties_UnitId",
                table: "Properties",
                column: "UnitId");



            migrationBuilder.CreateIndex(
                name: "IX_AppointmentDecisions_AppointmentId_DecidedAt",
                table: "AppointmentDecisions",
                columns: new[] { "AppointmentId", "DecidedAt" });


            migrationBuilder.CreateIndex(
                name: "IX_OwnerAccounts_Email",
                table: "OwnerAccounts",
                column: "Email",
                unique: true,
                filter: "DeletedAt IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OwnerAccounts_Status_IsActive",
                table: "OwnerAccounts",
                columns: new[] { "Status", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_OwnerDocuments_OwnerAccountId_Kind",
                table: "OwnerDocuments",
                columns: new[] { "OwnerAccountId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_OwnerUnits_City",
                table: "OwnerUnits",
                column: "City");

            migrationBuilder.CreateIndex(
                name: "IX_OwnerUnits_DedupKey",
                table: "OwnerUnits",
                column: "DedupKey",
                unique: true,
                filter: "DeletedAt IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OwnerUnits_OwnerAccountId_Status",
                table: "OwnerUnits",
                columns: new[] { "OwnerAccountId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitAppointments_BrokerUserId",
                table: "UnitAppointments",
                column: "BrokerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UnitAppointments_CompanyTenantId_Status",
                table: "UnitAppointments",
                columns: new[] { "CompanyTenantId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitAppointments_EndDate",
                table: "UnitAppointments",
                column: "EndDate");

            migrationBuilder.CreateIndex(
                name: "IX_UnitAppointments_UnitId",
                table: "UnitAppointments",
                column: "UnitId",
                unique: true,
                filter: "Mode = 'Exclusive' AND Status = 'Active'");

            migrationBuilder.CreateIndex(
                name: "IX_UnitAppointments_UnitId_Status",
                table: "UnitAppointments",
                columns: new[] { "UnitId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitDiscountOffers_UnitEnquiryId_Status",
                table: "UnitDiscountOffers",
                columns: new[] { "UnitEnquiryId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitDiscountOffers_UnitId_Status_ExpiresAt",
                table: "UnitDiscountOffers",
                columns: new[] { "UnitId", "Status", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitEnquiries_AppointmentId",
                table: "UnitEnquiries",
                column: "AppointmentId");

            migrationBuilder.CreateIndex(
                name: "IX_UnitEnquiries_CompanyTenantId_RegisteredAt",
                table: "UnitEnquiries",
                columns: new[] { "CompanyTenantId", "RegisteredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitEnquiries_UnitId_BuyerKey_First",
                table: "UnitEnquiries",
                columns: new[] { "UnitId", "BuyerKey" },
                unique: true,
                filter: "IsFirstForBuyer = 1");

            migrationBuilder.CreateIndex(
                name: "IX_UnitPhotos_UnitId_SortOrder",
                table: "UnitPhotos",
                columns: new[] { "UnitId", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitPriceChangeRequests_RequestedByTenantId_Status",
                table: "UnitPriceChangeRequests",
                columns: new[] { "RequestedByTenantId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitPriceChangeRequests_RequestedByUserId",
                table: "UnitPriceChangeRequests",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UnitPriceChangeRequests_UnitId_Status",
                table: "UnitPriceChangeRequests",
                columns: new[] { "UnitId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitPriceEvents_UnitId_RecordedAt",
                table: "UnitPriceEvents",
                columns: new[] { "UnitId", "RecordedAt" });


            migrationBuilder.AddForeignKey(
                name: "FK_Properties_OwnerUnits_UnitId",
                table: "Properties",
                column: "UnitId",
                principalTable: "OwnerUnits",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.DropForeignKey(
                name: "FK_Properties_OwnerUnits_UnitId",
                table: "Properties");

            migrationBuilder.DropTable(
                name: "AppointmentDecisions");


            migrationBuilder.DropTable(
                name: "OwnerDocuments");

            migrationBuilder.DropTable(
                name: "UnitDiscountOffers");

            migrationBuilder.DropTable(
                name: "UnitPhotos");

            migrationBuilder.DropTable(
                name: "UnitPriceChangeRequests");

            migrationBuilder.DropTable(
                name: "UnitPriceEvents");

            migrationBuilder.DropTable(
                name: "UnitEnquiries");

            migrationBuilder.DropTable(
                name: "UnitAppointments");

            migrationBuilder.DropTable(
                name: "OwnerUnits");

            migrationBuilder.DropTable(
                name: "OwnerAccounts");


            migrationBuilder.DropIndex(
                name: "IX_Properties_UnitId",
                table: "Properties");





            migrationBuilder.DropColumn(
                name: "LicenceAuthority",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "LicenceNumber",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "LicenceVerifiedAt",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "LicenceVerifiedByUserId",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "LicenceVerifiedNote",
                table: "Tenants");


            migrationBuilder.DropColumn(
                name: "PriceChangedAt",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "UnitId",
                table: "Properties");

        }
    }
}
