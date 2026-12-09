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
    ];

    public static TheoryData<string, Actor, int> Cases() => MatrixAssert.Cases(Rows);

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_role_may_do_exactly_what_the_design_allows(string endpoint, Actor actor, int expected)
    {
        using var client = await ClientForAsync(actor);
        var query = endpoint.Contains("branch=akl", StringComparison.Ordinal) ? $"{Week}&branchId={World.Auckland.Id}" : Week;

        var response = await GetReportAsync(client, "utilisation", query);

        await MatrixAssert.StatusAsync(response, expected);
    }
}
