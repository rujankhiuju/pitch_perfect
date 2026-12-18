using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ims.Api.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;

namespace Ims.ArchitectureTests;

public sealed class ArchitectureTests
{
    private static readonly Assembly[] ModuleAssemblies =
    {
        typeof(Ims.Modules.Identity.AuthService).Assembly,
        typeof(Ims.Modules.Catalog.CatalogService).Assembly,
        typeof(Ims.Modules.Inventory.InventoryService).Assembly,
        typeof(Ims.Modules.Sales.InvoicePostingService).Assembly,
        typeof(Ims.Modules.Purchase.PurchaseService).Assembly,
        typeof(Ims.Modules.Accounting.AccountingService).Assembly,
        typeof(Ims.Modules.Tax.VatTaxCalculator).Assembly,
        typeof(Ims.Modules.Sync.SyncService).Assembly,
        typeof(Ims.Modules.Reporting.ReportingService).Assembly
    };

    private static readonly string[] ModuleNames =
    {
        "Ims.Identity", "Ims.Catalog", "Ims.Inventory", "Ims.Sales", "Ims.Purchase",
        "Ims.Accounting", "Ims.Tax", "Ims.Sync", "Ims.Reporting"
    };

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Ims.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root containing Ims.slnx was not found.");
    }

    [Fact]
    public void ModuleProjects_ReferenceOnlyImsShared()
    {
        var root = RepoRoot();
        foreach (var module in ModuleNames)
        {
            var folder = module.Replace("Ims.", "");
            var csproj = Path.Combine(root, "src", "Modules", folder, module + ".csproj");
            Assert.True(File.Exists(csproj), $"Missing module project {csproj}");
            var doc = XDocument.Load(csproj);
            var projectRefs = doc.Descendants("ProjectReference")
                .Select(e => (string?)e.Attribute("Include"))
                .Where(v => v is not null)
                .Select(v => Path.GetFileName(v!.Replace('\\', '/')))
                .ToList();
            Assert.True(projectRefs.Count == 1 && projectRefs[0] == "Ims.Shared.csproj",
                $"{module} must reference only Ims.Shared but references: {string.Join(", ", projectRefs)}");
        }
    }

    [Fact]
    public void ModuleAssemblies_DoNotReferenceOtherModulesOrApi()
    {
        var api = typeof(AppDbContext).Assembly.GetName().Name!;
        foreach (var assembly in ModuleAssemblies)
        {
            var references = assembly.GetReferencedAssemblies().Select(r => r.Name ?? string.Empty).ToList();
            var forbidden = references.Where(r =>
                (r.StartsWith("Ims.", StringComparison.Ordinal) || r.StartsWith("Ims.Modules", StringComparison.Ordinal))
                && r != "Ims.Shared"
                && !string.Equals(r, assembly.GetName().Name, StringComparison.Ordinal)).ToList();
            Assert.True(forbidden.Count == 0, $"{assembly.GetName().Name} references forbidden assemblies: {string.Join(", ", forbidden)}");
            Assert.DoesNotContain(api, references);
        }
    }

    [Fact]
    public void ModuleSources_DoNotReferenceOtherModulesOrApiNamespaces()
    {
        var root = RepoRoot();
        var forbiddenPattern = new Regex(@"\bIms\.(Api|Modules\.[A-Za-z]+)\b", RegexOptions.Compiled);
        foreach (var folder in Directory.GetDirectories(Path.Combine(root, "src", "Modules")))
        {
            var moduleName = Path.GetFileName(folder);
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                    file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
                var text = File.ReadAllText(file);
                foreach (Match match in forbiddenPattern.Matches(text))
                {
                    var value = match.Value;
                    if (value.Equals($"Ims.Modules.{moduleName}", StringComparison.Ordinal)) continue;
                    Assert.Fail($"{Path.GetRelativePath(root, file)} has a forbidden cross-module reference: {value}");
                }
            }
        }
    }

    [Fact]
    public void SingleAppDbContext_ExistsInApiAndNoOtherDbContextTypeInSolution()
    {
        var contexts = new List<Type>();
        foreach (var assembly in ModuleAssemblies.Append(typeof(AppDbContext).Assembly))
        {
            foreach (var type in assembly.GetTypes())
            {
                if (type.IsAbstract || !typeof(DbContext).IsAssignableFrom(type)) continue;
                contexts.Add(type);
            }
        }
        var appContexts = contexts.Where(t => t.Name != "DbContext").ToList();
        Assert.Single(appContexts);
        Assert.Equal(typeof(AppDbContext), appContexts[0]);
        Assert.Equal("Ims.Api.Data", typeof(AppDbContext).Namespace);
    }

    [Fact]
    public void DomainTypes_UseDecimalNotFloatOrDouble_ForMonetaryQuantitiesAndRates()
    {
        var moneyName = new Regex("(Amount|Price|Cost|Quantity|Vat|Rate|Discount|Total|Balance|Limit|Paid|Change)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        var all = ModuleAssemblies.Append(typeof(Ims.Shared.Money.MoneyMath).Assembly);
        var offenders = new List<string>();
        foreach (var assembly in all)
        {
            foreach (var type in assembly.GetTypes())
            {
                if (type.Name.StartsWith("<>", StringComparison.Ordinal) || type.Name.Contains("AnonymousType")) continue;
                foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (property.PropertyType == typeof(float) || property.PropertyType == typeof(double) || property.PropertyType == typeof(float?) || property.PropertyType == typeof(double?))
                    {
                        if (moneyName.IsMatch(property.Name)) offenders.Add($"{type.FullName}.{property.Name}: {property.PropertyType.Name}");
                    }
                    if (moneyName.IsMatch(property.Name) && property.Name is "TaxableAmount" or "VatAmount" or "TotalAmount" or "PaidAmount" or "ChangeDue" or "LineTotal" or "UnitPrice" or "DiscountAmount" or "SalePrice" or "PurchasePrice" or "CreditLimit" or "Quantity" or "UnitCost")
                        Assert.True(property.PropertyType == typeof(decimal), $"{type.FullName}.{property.Name} must be decimal (was {property.PropertyType.Name}).");
                }
            }
        }
        Assert.True(offenders.Count == 0, "Float/double domain fields found: " + string.Join("; ", offenders));
    }

    [Fact]
    public void AllDecimalRounding_UsesMidpointRoundingAwayFromZero()
    {
        var root = RepoRoot();
        var roundCall = new Regex(@"\.Round\s*\(", RegexOptions.Compiled);
        foreach (var dir in new[] { Path.Combine(root, "src", "Modules"), Path.Combine(root, "src", "Shared"), Path.Combine(root, "src", "Api") })
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                    file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                    file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}")) continue;
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!roundCall.IsMatch(lines[i])) continue;
                    if (lines[i].Contains("Math.Round", StringComparison.Ordinal) && lines[i].Contains("MidpointRounding", StringComparison.Ordinal)) continue;
                    if (lines[i].Contains("MidpointRounding.AwayFromZero", StringComparison.Ordinal)) continue;
                    if (Path.GetFileName(file) == "MoneyMath.cs") continue;
                    // Multi-line call: join the next two lines for the check.
                    var joined = string.Join(" ", lines.Skip(i).Take(3));
                    if (joined.Contains("MidpointRounding.AwayFromZero", StringComparison.Ordinal)) continue;
                    Assert.Fail($"{Path.GetRelativePath(root, file)}:{i + 1} uses rounding without MidpointRounding.AwayFromZero: {lines[i].Trim()}");
                }
            }
        }
    }

    [Fact]
    public void Controllers_AreVersionedUnderApiV1_AndRequireAuthorizationExceptAllowlistedAnonymousActions()
    {
        var controllerTypes = typeof(AppDbContext).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t))
            .ToList();
        Assert.NotEmpty(controllerTypes);
        var anonymousAllowed = new HashSet<string>
        {
            "Ims.Api.Controllers.AuthController.Login",
            "Ims.Api.Controllers.AuthController.Refresh",
            "Ims.Api.Controllers.AuthController.Logout",
            "Ims.Api.Controllers.HealthController.Health",
            "Ims.Api.Controllers.StoreController.Health"
        };
        foreach (var controller in controllerTypes)
        {
            var route = controller.GetCustomAttribute<RouteAttribute>()?.Template;
            Assert.False(string.IsNullOrWhiteSpace(route), $"{controller.Name} needs a [Route] attribute.");
            Assert.StartsWith("api/v1", route!, StringComparison.Ordinal);
            Assert.DoesNotContain("api/v2", route!, StringComparison.OrdinalIgnoreCase);

            var controllerAuthorized = controller.GetCustomAttribute<AuthorizeAttribute>() is not null;
            foreach (var action in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                         .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any()))
            {
                var allowAnonymous = action.GetCustomAttribute<AllowAnonymousAttribute>() is not null
                                     || controller.GetCustomAttribute<AllowAnonymousAttribute>() is not null;
                var actionAuthorized = action.GetCustomAttribute<AuthorizeAttribute>() is not null;
                var fullName = $"{controller.FullName}.{action.Name}";
                if (allowAnonymous)
                {
                    Assert.True(anonymousAllowed.Contains(fullName), $"Unexpected [AllowAnonymous] action: {fullName}");
                }
                else
                {
                    Assert.True(controllerAuthorized || actionAuthorized, $"Action {fullName} is missing [Authorize].");
                }
            }
        }
    }

    [Fact]
    public void Controllers_DoNotContainRawSqlOrTenantSessionSet()
    {
        var root = RepoRoot();
        var controllersDir = Path.Combine(root, "src", "Api", "Controllers");
        var bad = new Regex(@"\b(SET\s+app\.|set_config|FromSqlRaw|ExecuteSqlRaw)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        foreach (var file in Directory.EnumerateFiles(controllersDir, "*.cs"))
        {
            var text = File.ReadAllText(file);
            Assert.False(bad.IsMatch(text), $"{Path.GetFileName(file)} must not issue raw SQL/tenant settings directly.");
        }
    }

    [Fact]
    public void TenantContextSetter_UsesTransactionLocalSetConfig_NeverSessionSet()
    {
        var root = RepoRoot();
        var file = Path.Combine(root, "src", "Api", "Infrastructure", "DbTenantContextSetter.cs");
        var text = File.ReadAllText(file);
        Assert.Contains("set_config('app.current_org_id'", text);
        Assert.Contains("set_config('app.current_branch_id'", text);
        Assert.Contains("@org", text);
        Assert.Matches(@",\s*true\)", text);
        Assert.DoesNotContain("SET app.", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SET LOCAL", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("BeginTransaction", File.ReadAllText(Path.Combine(root, "src", "Api", "Infrastructure", "TenantTransactionMiddleware.cs")));
    }

    [Fact]
    public void InitialMigration_EnablesForcedRls_AppendOnlyTriggers_SecurityDefinerFunctionsAndGrants()
    {
        var root = RepoRoot();
        var migrationFiles = Directory.GetFiles(Path.Combine(root, "src", "Api", "Migrations"), "*_InitialCreate.cs");
        Assert.NotEmpty(migrationFiles);
        var migration = File.ReadAllText(migrationFiles.OrderBy(f => f).First());
        Assert.Contains("ENABLE ROW LEVEL SECURITY", migration);
        Assert.Contains("FORCE ROW LEVEL SECURITY", migration);
        Assert.Contains("CREATE POLICY tenant_isolation", migration);
        Assert.Contains("current_setting(''app.current_org_id'', true)", migration);
        Assert.Contains("prevent_update_delete", migration);
        Assert.Contains("prevent_truncate", migration);
        foreach (var table in new[] { "stock_ledger", "journal_lines", "audit_log", "invoices", "invoice_lines", "payments", "credit_notes", "purchase_bills" })
            Assert.Contains(table, migration);
        Assert.Contains("SECURITY DEFINER", migration);
        Assert.Contains("GRANT SELECT, INSERT, UPDATE, DELETE", migration);
        var initSql = File.ReadAllText(Path.Combine(root, "scripts", "db", "init.sql"));
        Assert.Contains("app_migrator", initSql);
        Assert.Contains("app_user", initSql);
        Assert.Contains("NOBYPASSRLS", initSql);
        Assert.Contains("BYPASSRLS", initSql);
        var allMigrations = string.Join('\n', Directory.GetFiles(Path.Combine(root, "src", "Api", "Migrations"), "*.cs")
            .Select(File.ReadAllText));
        Assert.Contains("TO app_user", allMigrations);
    }

    [Fact]
    public void ReportingModule_ReadsOnlyReportingViews()
    {
        var root = RepoRoot();
        var reportingDir = Path.Combine(root, "src", "Modules", "Reporting");
        foreach (var file in Directory.EnumerateFiles(reportingDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(file);
            if (!text.Contains("FromSqlRaw", StringComparison.Ordinal) && !text.Contains("SqlQueryRaw", StringComparison.Ordinal)) continue;
            var tableRefs = Regex.Matches(text, @"(sales|catalog|inventory|accounting|purchase|identity)\.\w+");
            Assert.True(tableRefs.Count == 0, $"Reporting must query reporting.* views only; found table reference in {Path.GetFileName(file)}.");
        }
    }

    [Fact]
    public void Accounting_DecouplesFromSalesViaDomainEventHandlers()
    {
        var accounting = typeof(Ims.Modules.Accounting.AccountingService).Assembly;
        var handlers = accounting.GetTypes()
            .Where(t => !t.IsAbstract && t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(Ims.Shared.Events.IDomainEventHandler<>)))
            .ToList();
        Assert.Contains(handlers, h => h.Name.Contains("Invoice", StringComparison.Ordinal));
        Assert.Contains(handlers, h => h.Name.Contains("CreditNote", StringComparison.Ordinal));
        Assert.Contains(handlers, h => h.Name.Contains("PurchaseBill", StringComparison.Ordinal));
        Assert.DoesNotContain("Ims.Modules.Sales", accounting.GetReferencedAssemblies().Select(a => a.Name));
    }
}
