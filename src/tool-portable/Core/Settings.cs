// Compatibility for the shared Configuration constructor. The portable editor
// keeps display units in the configuration; it does not use Windows settings.
namespace BBSFW.Properties;

internal sealed class Settings
{
    public static Settings Default { get; } = new();
    public bool UseFreedomUnits => false;
}
