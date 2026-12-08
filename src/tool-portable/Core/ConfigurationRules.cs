using System.Reflection;
using BBSFW.Model;

namespace BBSFW.Portable;

public static class ConfigurationRules
{
    // Archiving a read configuration must work even when that configuration
    // cannot be written safely. Only enforce shape and finite numeric values.
    public static void ValidateStructure(Configuration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        foreach (var field in typeof(Configuration).GetFields(BindingFlags.Public | BindingFlags.Instance))
            if (field.GetValue(config) is float number && !float.IsFinite(number))
                throw new ArgumentException($"{field.Name} must be finite.");
        if (config.StandardAssistLevels?.Length != 10 || config.SportAssistLevels?.Length != 10)
            throw new ArgumentException("Each assist page must contain exactly 10 levels.");
        foreach (var level in config.StandardAssistLevels.Concat(config.SportAssistLevels))
            if (level == null || !float.IsFinite(level.TorqueAmplificationFactor))
                throw new ArgumentException("Invalid assist level structure or non-finite torque amplification.");
    }

    public static void Validate(Configuration config, BbsfwConnection.Controller controller)
    {
        ValidateStructure(config);
        if (controller == BbsfwConnection.Controller.Unknown)
            throw new InvalidOperationException("Select a supported controller first.");
        // XML files intentionally do not contain Target. Always validate against
        // the connected (or explicitly selected offline) controller.
        uint limit = controller switch
        {
            BbsfwConnection.Controller.BBSHD => 33,
            BbsfwConnection.Controller.BBS02 => 30,
            BbsfwConnection.Controller.TSDZ2 => 20,
            _ => throw new InvalidOperationException("Unsupported controller.")
        };
        if (config.MaxCurrentAmps > limit)
            throw new ArgumentException($"Max current must not exceed {limit} A for {controller}.");
        foreach (var field in typeof(Configuration).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            object value = field.GetValue(config);
            if (field.FieldType.IsEnum && !Enum.IsDefined(field.FieldType, value))
                throw new ArgumentException($"Invalid value for {field.Name}.");
        }
        if (config.MaxBatteryVolts is < 1 or > 100 || config.WheelSizeInch is < 10 or > 40)
            throw new ArgumentException("Battery voltage or wheel size is out of range.");
        if (config.LowCutoffVolts >= config.MaxBatteryVolts)
            throw new ArgumentException("Low voltage cutoff must be below maximum battery voltage.");
        if (config.PasStopDelayMilliseconds % 10 != 0)
            throw new ArgumentException("PAS stop delay must be a multiple of 10 ms.");
        foreach (var level in config.StandardAssistLevels.Concat(config.SportAssistLevels))
        {
            if (level.TorqueAmplificationFactor is < 0 or > 25.5f || ((byte)level.Type & 0x80) != 0)
                throw new ArgumentException("Invalid assist level.");
            if (controller != BbsfwConnection.Controller.TSDZ2 && level.Type.HasFlag(Configuration.AssistFlagsType.PasTorque))
                throw new ArgumentException("Torque PAS is only supported on TSDZ2.");
            var flags = level.Type;
            bool pas = flags.HasFlag(Configuration.AssistFlagsType.Pas);
            bool variable = flags.HasFlag(Configuration.AssistFlagsType.PasVariable);
            bool torque = flags.HasFlag(Configuration.AssistFlagsType.PasTorque);
            if ((pas && flags.HasFlag(Configuration.AssistFlagsType.Cruise)) ||
                ((variable || torque) && !pas) || (variable && torque) ||
                (variable && flags.HasFlag(Configuration.AssistFlagsType.Throttle)))
                throw new ArgumentException("Invalid assist options: PAS and Cruise cannot be combined; select only one PAS variant, and disable separate throttle for Variable PAS.");
        }
        config.Validate();
    }
}
