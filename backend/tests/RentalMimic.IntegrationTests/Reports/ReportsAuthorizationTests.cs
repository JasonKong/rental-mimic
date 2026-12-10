using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Reports;

/// <summary>Every role against every report: region managers and admins read; staff are refused; a branch outside a manager's region is 404.</summary>
public sealed class ReportsAuthorizationTests(ApiFactory api) : ReportsTestBase(api)
{
    private static readonly (string Endpoint, int[] Expected)[] Rows =
    [
        //                                       Admin OwnMgr OtherMgr Staff Anon
        ("GET /reports/utilisation?branch=akl",   [200, 200, 404, 403, 401]),
        ("GET /reports/utilisation",              [200, 200, 200, 403, 401]),
        ("GET /reports/revenue?branch=akl",       [200, 200, 404, 403, 401]),
        ("GET /reports/revenue",                  [200, 200, 200, 403, 401]),
        ("GET /reports/repairs?branch=akl",       [200, 200, 404, 403, 401]),
        ("GET /reports/repairs",                  [200, 200, 200, 403, 401]),
        ("GET /reports/receivables?branch=akl",   [200, 200, 404, 403, 401]),
        ("GET /reports/receivables",              [200, 200, 200, 403, 401]),
    ];

    public static TheoryData<string, Actor, int> Cases() => MatrixAssert.Cases(Rows);

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_role_may_do_exactly_what_the_design_allows(string endpoint, Actor actor, int expected)
    {
        using var client = await ClientForAsync(actor);
        var report = endpoint.Split(' ')[1].Split('?')[0].Replace("/reports/", string.Empty, StringComparison.Ordinal);
        var query = endpoint.Contains("branch=akl", StringComparison.Ordinal) ? $"{Week}&branchId={World.Auckland.Id}" : Week;

        var response = await GetReportAsync(client, report, query);

        await MatrixAssert.StatusAsync(response, expected);
    }
}
