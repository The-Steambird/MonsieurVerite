using System.Windows;
using System.Windows.Interop;
using MonsieurVerite.Views;

namespace MonsieurVerite.Tests;

public class DialogTests
{
    // The build accepts a binding that throws once its window loads. The error handler shows a
    // MessageDialog itself, and one that cannot load therefore closes the app.
    [Fact]
    public void DialogsWithALinkLoad() => Sta.Run(() =>
    {
        new App().InitializeComponent();
        var owner = new Window();
        new WindowInteropHelper(owner).EnsureHandle();

        _ = Activator.CreateInstance(typeof(MessageDialog), nonPublic: true);
        _ = new AboutDialog(hasEngine: false, engineVersion: null);
        _ = new ReleaseHistoryDialog(owner);
    });
}
