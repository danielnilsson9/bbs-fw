// Compatibility for the shared Configuration constructor. The portable editor
// persists display units through ConfigurationFile; it does not use Windows settings.
namespace BBSFW.Properties;

internal sealed class Settings
{
    public static Settings Default { get; } = new();
    public bool UseFreedomUnits => false;
}
