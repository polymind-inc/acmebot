using Acmebot.App.Functions.Http;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace Acmebot.App.Tests;

public sealed class GetOperationTests
{
    [Theory]
    [InlineData(OrchestrationRuntimeStatus.Completed, 200)]
    [InlineData(OrchestrationRuntimeStatus.Pending, 202)]
    [InlineData(OrchestrationRuntimeStatus.Running, 202)]
    [InlineData(OrchestrationRuntimeStatus.Failed, 500)]
    [InlineData(OrchestrationRuntimeStatus.Terminated, 500)]
    [InlineData(OrchestrationRuntimeStatus.Suspended, 500)]
    public void GetResult_ReportsSuccessOnlyForCompletedOperations(OrchestrationRuntimeStatus status, int expected)
    {
        using var services = new ServiceCollection().AddLogging().AddMvcCore().Services.BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        var function = new GetOperation(new HttpContextAccessor { HttpContext = context }, NullLogger<GetOperation>.Instance);
        var metadata = new OrchestrationMetadata("IssueCertificate", "abc") { RuntimeStatus = status };

        var result = function.GetResult(metadata, () => "/api/operations/abc");

        Assert.Equal(expected, Assert.IsAssignableFrom<IStatusCodeActionResult>(result).StatusCode);
    }
}
