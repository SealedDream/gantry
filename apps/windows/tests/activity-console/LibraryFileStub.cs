namespace Bastion.Shell;

/// <summary>Stand-in for the app's LibraryFile (LibraryFile.cs needs App.xaml.cs and AppLog): Interop\PersonalNative.cs reads
/// LibraryFile.Stored since #1533. No stored choice, so the console tests use the default library path.</summary>
public static class LibraryFile
{
    public static string? Stored => null;
}
