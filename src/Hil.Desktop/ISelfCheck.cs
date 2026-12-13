namespace Hil.Desktop;

/// <summary>
/// Implemented by workspace views that can exercise their own commands headlessly.
/// The Windows UI smoke test (tests/Hil.UiSmoke) calls it while the workspace is visible
/// and fails the build on exceptions. Each returned line is written to the CI log.
/// </summary>
public interface ISelfCheck
{
    IEnumerable<string> RunSelfCheck();
}
