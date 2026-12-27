using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ledger.Api.Data.Migrations
{
    /// <summary>
    /// The database's own check that debits equal credits, for anything that
    /// writes without going through JournalEntry.Create (a script, a bug, psql).
    ///
    /// DEFERRABLE INITIALLY DEFERRED makes it run at COMMIT. It has to: lines
    /// are inserted one at a time, so an entry is briefly unbalanced on the way.
    /// </summary>
    public partial class EnforceBalancedEntries : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE FUNCTION assert_entry_balanced(entry_id uuid) RETURNS void
                LANGUAGE plpgsql AS $$
                DECLARE
                    line_count int;
                    difference numeric;
                BEGIN
                    -- The entry itself was deleted, so there is nothing to check.
                    IF NOT EXISTS (SELECT 1 FROM "JournalEntries" WHERE "Id" = entry_id) THEN
                        RETURN;
                    END IF;

                    SELECT count(*),
                           coalesce(sum(CASE "Side" WHEN 'Debit' THEN "Amount" ELSE -"Amount" END), 0)
                      INTO line_count, difference
                      FROM "JournalLines" WHERE "JournalEntryId" = entry_id;

                    IF line_count < 2 OR difference <> 0 THEN
                        RAISE EXCEPTION 'Journal entry % is not balanced (% lines, debits - credits = %)',
                            entry_id, line_count, difference
                            USING ERRCODE = 'check_violation';
                    END IF;
                END $$;

                CREATE FUNCTION check_entry_from_entry() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    PERFORM assert_entry_balanced(NEW."Id");
                    RETURN NULL;
                END $$;

                CREATE FUNCTION check_entry_from_line() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP <> 'INSERT' THEN PERFORM assert_entry_balanced(OLD."JournalEntryId"); END IF;
                    IF TG_OP <> 'DELETE' THEN PERFORM assert_entry_balanced(NEW."JournalEntryId"); END IF;
                    RETURN NULL;
                END $$;

                CREATE CONSTRAINT TRIGGER entry_is_balanced
                    AFTER INSERT ON "JournalEntries"
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION check_entry_from_entry();

                CREATE CONSTRAINT TRIGGER entry_is_balanced
                    AFTER INSERT OR UPDATE OR DELETE ON "JournalLines"
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION check_entry_from_line();
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER entry_is_balanced ON "JournalLines";
                DROP TRIGGER entry_is_balanced ON "JournalEntries";
                DROP FUNCTION check_entry_from_line();
                DROP FUNCTION check_entry_from_entry();
                DROP FUNCTION assert_entry_balanced(uuid);
                """);
        }
    }
}
