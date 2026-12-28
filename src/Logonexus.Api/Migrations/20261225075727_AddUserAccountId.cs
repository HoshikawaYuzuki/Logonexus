using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Logonexus.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddUserAccountId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AccountId",
                table: "AspNetUsers",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUsers_AccountId",
                table: "AspNetUsers",
                column: "AccountId",
                unique: true);

            migrationBuilder.Sql("""
                DO $$
                DECLARE
                    account record;
                    candidate integer;
                BEGIN
                    IF (SELECT count(*) FROM "AspNetUsers") > 90000000 THEN
                        RAISE EXCEPTION 'The eight-digit account ID space is exhausted.';
                    END IF;

                    FOR account IN SELECT "Id" FROM "AspNetUsers" WHERE "AccountId" IS NULL LOOP
                        LOOP
                            candidate := floor(random() * 90000000)::integer + 10000000;
                            EXIT WHEN NOT EXISTS (SELECT 1 FROM "AspNetUsers" WHERE "AccountId" = candidate);
                        END LOOP;
                        UPDATE "AspNetUsers" SET "AccountId" = candidate WHERE "Id" = account."Id";
                    END LOOP;

                    UPDATE "AspNetUsers"
                    SET "PhoneNumber" = '09' || lpad(floor(random() * 100000000)::bigint::text, 8, '0'),
                        "PhoneNumberConfirmed" = false
                    WHERE "IsAdmin" = true AND ("PhoneNumber" IS NULL OR btrim("PhoneNumber") = '');
                END $$;
                """);

            migrationBuilder.AlterColumn<int>(
                name: "AccountId",
                table: "AspNetUsers",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_AspNetUsers_AccountId",
                table: "AspNetUsers",
                sql: "\"AccountId\" BETWEEN 10000000 AND 99999999");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AspNetUsers_AccountId",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AspNetUsers_AccountId",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "AccountId",
                table: "AspNetUsers");
        }
    }
}
