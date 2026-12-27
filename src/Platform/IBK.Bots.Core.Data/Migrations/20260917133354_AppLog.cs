using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// <c>core.app_log</c> (plan/06, DB_SCHEMA §1.7): the partitioned log table, its id sequence, the two partition
    /// maintenance functions and the first week of daily partitions. Written in raw SQL because the table is not part
    /// of the model — see <see cref="AppLogSchema"/> for why.
    /// </summary>
    public partial class AppLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateAppLog();
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(AppLogSchema.DropSql);
        }
    }
}
