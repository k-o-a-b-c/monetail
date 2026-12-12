using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Connection;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class UiIndependenceTests
{
    [Theory]
    [InlineData(typeof(MonetailApiClient))]
    [InlineData(typeof(ConnectionSettingsViewModel))]
    public void LibraryDoesNotReferenceUiAssemblies(Type libraryType)
    {
        string[] uiAssemblies =
        [
            "Monetail.WinUI", "Microsoft.UI.Xaml", "Windows.UI.Xaml", "Microsoft.WinUI",
            "PresentationCore", "PresentationFramework", "System.Windows.Forms", "System.Xaml"
        ];

        Assert.DoesNotContain(libraryType.Assembly.GetReferencedAssemblies(), reference =>
            uiAssemblies.Any(ui => string.Equals(reference.Name, ui, StringComparison.OrdinalIgnoreCase) ||
                reference.Name!.StartsWith(ui + ".", StringComparison.OrdinalIgnoreCase)));
    }
}
