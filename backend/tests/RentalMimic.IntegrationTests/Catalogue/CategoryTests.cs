using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Catalogue;

public sealed class CategoryTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task The_tree_lists_top_level_categories_and_their_subcategories_in_order_with_product_counts()
    {
        await Api.CreateWorldAsync();
        var lifting = await Api.CreateCategoryAsync("Lifting", sortOrder: 1);
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving", sortOrder: 0);
        var loaders = await Api.CreateCategoryAsync("Loaders", earthmoving, sortOrder: 1);
        var excavators = await Api.CreateCategoryAsync("Excavators", earthmoving, sortOrder: 0);
        await Api.CreateCategoryAsync("Scissor lifts", lifting);
        await Api.CreateCategoryAsync("Boom lifts", lifting);
        await Api.CreateProductAsync(excavators, "EXC-17", "1.7 t excavator");
        await Api.CreateProductAsync(excavators, "EXC-55", "5.5 t excavator", isActive: false);
        await Api.CreateProductAsync(loaders, "LDR-1", "Skid steer loader");
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var tree = await (await client.SendJsonAsync(HttpMethod.Get, "/api/categories")).ReadOkJsonAsync<List<CategoryTreeNode>>();

        Assert.Equal(["Earthmoving", "Lifting"], tree.Select(c => c.Name));
        Assert.Equal(["Excavators", "Loaders"], tree[0].Children.Select(c => c.Name));
        Assert.Equal([2, 1], tree[0].Children.Select(c => c.ProductCount));
        Assert.Equal(3, tree[0].ProductCount);
        Assert.All(tree[0].Children, c => Assert.Equal(earthmoving.Id, c.ParentId));
        // Equal sort orders fall back to the name.
        Assert.Equal(["Boom lifts", "Scissor lifts"], tree[1].Children.Select(c => c.Name));
        Assert.Equal(0, tree[1].ProductCount);
    }

    [Fact]
    public async Task A_category_is_read_by_id_and_a_top_level_one_counts_its_subcategories_products()
    {
        await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var excavators = await Api.CreateCategoryAsync("Excavators", earthmoving);
        await Api.CreateProductAsync(excavators, "EXC-17", "1.7 t excavator");
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var top = await (await client.SendJsonAsync(HttpMethod.Get, $"/api/categories/{earthmoving.Id}")).ReadOkJsonAsync<CategoryResponse>();
        var sub = await (await client.SendJsonAsync(HttpMethod.Get, $"/api/categories/{excavators.Id}")).ReadOkJsonAsync<CategoryResponse>();

        Assert.Equal(new CategoryResponse(earthmoving.Id, null, "Earthmoving", "earthmoving", 0, 1), top);
        Assert.Equal(new CategoryResponse(excavators.Id, earthmoving.Id, "Excavators", "excavators", 0, 1), sub);
    }

    [Fact]
    public async Task An_admin_adds_categories_after_the_others_with_the_same_parent()
    {
        var world = await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving", sortOrder: 4);
        await Api.CreateCategoryAsync("Excavators", earthmoving, sortOrder: 2);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var lifting = await (await client.SendJsonAsync(HttpMethod.Post, "/api/categories", new { name = "  Lifting " }))
            .ReadOkJsonAsync<CategoryResponse>(HttpStatusCode.Created);
        var loaders = await (await client.SendJsonAsync(HttpMethod.Post, "/api/categories", new { name = "Loaders", parentId = earthmoving.Id }))
            .ReadOkJsonAsync<CategoryResponse>(HttpStatusCode.Created);
        var firstChild = await (await client.SendJsonAsync(HttpMethod.Post, "/api/categories", new { name = "Boom lifts", parentId = lifting.Id }))
            .ReadOkJsonAsync<CategoryResponse>(HttpStatusCode.Created);

        Assert.Equal(new CategoryResponse(lifting.Id, null, "Lifting", "lifting", 5, 0), lifting);
        Assert.Equal(new CategoryResponse(loaders.Id, earthmoving.Id, "Loaders", "loaders", 3, 0), loaders);
        Assert.Equal(0, firstChild.SortOrder);
        var stored = await Api.QueryAsync(db => db.Set<Category>().SingleAsync(c => c.Id == lifting.Id, Ct));
        Assert.Equal((ApiFactory.StartTime, world.Admin.Id), (stored.CreatedAt, stored.CreatedBy));
    }

    [Fact]
    public async Task Categories_are_two_levels_deep()
    {
        await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var excavators = await Api.CreateCategoryAsync("Excavators", earthmoving);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var underSubcategory = await client.SendJsonAsync(HttpMethod.Post, "/api/categories", new { name = "Mini", parentId = excavators.Id });
        var underNothing = await client.SendJsonAsync(HttpMethod.Post, "/api/categories", new { name = "Mini", parentId = 999_999 });

        await AssertFieldError(underSubcategory, "parentId");
        await AssertFieldError(underNothing, "parentId");
        Assert.Equal(2, await Api.QueryAsync(db => db.Set<Category>().CountAsync(Ct)));
    }

    [Fact]
    public async Task A_name_is_unique_among_the_categories_with_the_same_parent_ignoring_case()
    {
        await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var lifting = await Api.CreateCategoryAsync("Lifting");
        await Api.CreateCategoryAsync("Accessories", earthmoving);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var topLevel = await client.SendJsonAsync(HttpMethod.Post, "/api/categories", new { name = "earthMOVING" });
        var sibling = await client.SendJsonAsync(HttpMethod.Post, "/api/categories", new { name = "accessories", parentId = earthmoving.Id });
        var elsewhere = await client.SendJsonAsync(HttpMethod.Post, "/api/categories", new { name = "Accessories", parentId = lifting.Id });

        await AssertFieldError(topLevel, "name");
        await AssertFieldError(sibling, "name");
        Assert.Equal(HttpStatusCode.Created, elsewhere.StatusCode);
    }

    [Theory]
    [InlineData("", 0, "name")]
    [InlineData("   ", 0, "name")]
    [InlineData("A name that is fifty-one characters long, one extra", 0, "name")]
    [InlineData("Earthmoving", -1, "sortOrder")]
    public async Task Invalid_category_fields_are_field_errors(string name, int sortOrder, string field)
    {
        await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var update = await client.SendJsonAsync(HttpMethod.Put, $"/api/categories/{earthmoving.Id}", new { name, sortOrder });

        await AssertFieldError(update, field);
        if (field == "name")
        {
            await AssertFieldError(await client.SendJsonAsync(HttpMethod.Post, "/api/categories", new { name }), "name");
        }
    }

    [Fact]
    public async Task Moving_a_category_renumbers_the_others_with_the_same_parent()
    {
        await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var excavators = await Api.CreateCategoryAsync("Excavators", earthmoving, sortOrder: 0);
        await Api.CreateCategoryAsync("Loaders", earthmoving, sortOrder: 5);
        var compactors = await Api.CreateCategoryAsync("Compactors", earthmoving, sortOrder: 9);
        await Api.CreateCategoryAsync("Lifting", sortOrder: 0);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var moved = await (await client.SendJsonAsync(HttpMethod.Put, $"/api/categories/{compactors.Id}", new { name = "Rollers", sortOrder = 0 }))
            .ReadOkJsonAsync<CategoryResponse>();
        var last = await (await client.SendJsonAsync(HttpMethod.Put, $"/api/categories/{excavators.Id}", new { name = "Excavators", sortOrder = 99 }))
            .ReadOkJsonAsync<CategoryResponse>();

        Assert.Equal(("Rollers", 0), (moved.Name, moved.SortOrder));
        Assert.Equal(2, last.SortOrder);
        var order = await Api.QueryAsync(db => db.Set<Category>().Where(c => c.ParentId == earthmoving.Id)
            .OrderBy(c => c.SortOrder).Select(c => $"{c.SortOrder}:{c.Name}").ToListAsync(Ct));
        Assert.Equal(["0:Rollers", "1:Loaders", "2:Excavators"], order);
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<Category>().Where(c => c.Name == "Lifting").Select(c => c.SortOrder).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Renaming_checks_the_name_against_the_other_categories_only()
    {
        await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        await Api.CreateCategoryAsync("Lifting", sortOrder: 1);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var taken = await client.SendJsonAsync(HttpMethod.Put, $"/api/categories/{earthmoving.Id}", new { name = "LIFTING", sortOrder = 0 });
        var caseOnly = await client.SendJsonAsync(HttpMethod.Put, $"/api/categories/{earthmoving.Id}", new { name = "EARTHMOVING", sortOrder = 0 });

        await AssertFieldError(taken, "name");
        Assert.Equal("EARTHMOVING", (await caseOnly.ReadOkJsonAsync<CategoryResponse>()).Name);
    }

    [Fact]
    public async Task Only_an_empty_category_can_be_deleted()
    {
        await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var excavators = await Api.CreateCategoryAsync("Excavators", earthmoving);
        var loaders = await Api.CreateCategoryAsync("Loaders", earthmoving);
        await Api.CreateProductAsync(excavators, "EXC-17", "1.7 t excavator");
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        await AssertProblem(await client.SendJsonAsync(HttpMethod.Delete, $"/api/categories/{earthmoving.Id}"), HttpStatusCode.Conflict, "CONFLICT");
        await AssertProblem(await client.SendJsonAsync(HttpMethod.Delete, $"/api/categories/{excavators.Id}"), HttpStatusCode.Conflict, "CONFLICT");
        var deleted = await client.SendJsonAsync(HttpMethod.Delete, $"/api/categories/{loaders.Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(["Earthmoving", "Excavators"], await Api.QueryAsync(db => db.Set<Category>().OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(Ct)));
    }

    [Fact]
    public async Task A_category_that_does_not_exist_is_404()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        await AssertProblem(await client.SendJsonAsync(HttpMethod.Get, "/api/categories/999999"), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(
            await client.SendJsonAsync(HttpMethod.Put, "/api/categories/999999", new { name = "Gone", sortOrder = 0 }),
            HttpStatusCode.NotFound,
            "NOT_FOUND");
        await AssertProblem(await client.SendJsonAsync(HttpMethod.Delete, "/api/categories/999999"), HttpStatusCode.NotFound, "NOT_FOUND");
    }
}
