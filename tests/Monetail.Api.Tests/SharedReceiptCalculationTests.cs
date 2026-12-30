using Monetail.Domain.Receipts;
using Xunit;

namespace Monetail.Api.Tests;

public sealed class SharedReceiptCalculationTests
{
    [Fact]
    public void ApiReferencesDependencyFreeCalculationAssembly()
    {
        var assembly = typeof(ReceiptCalculator).Assembly;
        Assert.Equal("Monetail.Domain", assembly.GetName().Name);
        Assert.Contains(typeof(Program).Assembly.GetReferencedAssemblies(), a => a.Name == assembly.GetName().Name);
        var runtimeDirectory = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
        Assert.All(assembly.GetReferencedAssemblies(), reference =>
            Assert.True(File.Exists(Path.Combine(runtimeDirectory, reference.Name + ".dll")),
                $"{assembly.GetName().Name} references a non-BCL assembly: {reference.Name}"));
    }
}
