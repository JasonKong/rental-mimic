-- The statements SQL Server has cached for RentalMimicLarge, most logical reads per run first,
-- with how each plan reaches its tables: Index Seek or Index Scan (or Clustered Index ...), the
-- table and the index. Run it after scripts/measure.sh, for example:
--
--   docker compose exec -T sqlserver sh -c '/opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa \
--     -P "$MSSQL_SA_PASSWORD" -d RentalMimicLarge -y 0 -W -s "|" -i /dev/stdin' < scripts/query-plans.sql
--
-- To start from a clean cache first: DBCC FREEPROCCACHE (on a development server only).
SET NOCOUNT ON;
-- sqlcmd starts with QUOTED_IDENTIFIER off, and the XML methods below need it on.
SET QUOTED_IDENTIFIER ON;

WITH XMLNAMESPACES (DEFAULT 'http://schemas.microsoft.com/sqlserver/2004/07/showplan'),
statements AS (
    SELECT
        qs.execution_count AS runs,
        qs.total_logical_reads / qs.execution_count AS reads,
        CAST(qs.total_elapsed_time / qs.execution_count / 1000.0 AS decimal(10, 1)) AS ms,
        SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
            (CASE qs.statement_end_offset WHEN -1 THEN DATALENGTH(st.text) ELSE qs.statement_end_offset END
                - qs.statement_start_offset) / 2 + 1) AS statement,
        TRY_CAST(qp.query_plan AS xml) AS query_plan
    FROM sys.dm_exec_query_stats AS qs
    CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
    CROSS APPLY sys.dm_exec_text_query_plan(qs.plan_handle, qs.statement_start_offset, qs.statement_end_offset) AS qp
    WHERE qp.dbid = DB_ID(N'RentalMimicLarge')
)
SELECT TOP (40)
    runs,
    reads,
    ms,
    STUFF((
        SELECT DISTINCT ', ' + op.value('@PhysicalOp', 'varchar(60)') + ' '
            + REPLACE(REPLACE(op.value('(*/Object/@Table)[1]', 'varchar(128)'), '[', ''), ']', '') + '.'
            + REPLACE(REPLACE(op.value('(*/Object/@Index)[1]', 'varchar(128)'), '[', ''), ']', '')
        FROM query_plan.nodes('//RelOp[IndexScan or TableScan]') AS n(op)
        FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, '') AS access,
    LEFT(REPLACE(REPLACE(statement, CHAR(13), ' '), CHAR(10), ' '), 300) AS statement
FROM statements
WHERE statement NOT LIKE '%sys.%'
ORDER BY reads DESC;
