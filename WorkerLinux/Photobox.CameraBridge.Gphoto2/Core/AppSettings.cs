using System.Runtime.Serialization;

namespace Photobox.CameraBridge.Gphoto2.Core;

/// <summary>
/// Linux-Äquivalent von Worker/Photobox.CameraBridge/Core/AppSettings.cs (siehe
/// WorkerLinux/spec.md "Compatibility requirements"). Relative Pfade (insbesondere
/// DefaultCaptureFolder) werden relativ zu AppContext.BaseDirectory aufgelöst, niemals
/// als Windows-Pfad (kein "C:\...").
/// </summary>
[DataContract]
public sealed class AppSettings
{
    [DataMember(Name = "liveViewFps")]
    public int LiveViewFps { get; set; } = 20;

    [DataMember(Name = "keepAliveSeconds")]
    public int KeepAliveSeconds { get; set; } = 60;

    [DataMember(Name = "defaultCaptureFolder")]
    public string DefaultCaptureFolder { get; set; } = "captures";

    /// <summary>
    /// Pfad/Name des gphoto2-Executables. Default "gphoto2" sucht zuerst im lokalen Bundle.
    /// Erlaubt Override z.B. auf eine spezifische Installation.
    /// </summary>
    [DataMember(Name = "gphotoBinary")]
    public string GphotoBinary { get; set; } = "gphoto2";

    /// <summary>
    /// Pipe-Name-Override, siehe spec.md "Konfiguration / Pipe-Kompatibilität".
    /// Wird separat über Program.ReadPipeNameFromAppSettingsJson gelesen (identisches
    /// appsettings.json, daher kein zusätzliches Feld hier nötig) - vorhanden, damit ein
    /// einzelnes appsettings.json beide Aspekte beschreiben kann.
    /// </summary>
    [DataMember(Name = "pipeName")]
    public string? PipeName { get; set; }

    /// <summary>
    /// "gphoto2" (Default) oder "v4l2" (Webcam, nur zum Entwickeln). Die Umgebungsvariable
    /// PHOTOBOX_CAMERA_BACKEND hat Vorrang, damit die eingecheckte appsettings.json nicht
    /// für lokale Entwicklung geändert werden muss.
    /// </summary>
    [DataMember(Name = "cameraBackend")]
    public string? CameraBackend { get; set; }

    public bool UseV4l2
    {
        get
        {
            var env = System.Environment.GetEnvironmentVariable("PHOTOBOX_CAMERA_BACKEND");
            var backend = string.IsNullOrWhiteSpace(env) ? CameraBackend : env;
            return string.Equals(backend?.Trim(), "v4l2", System.StringComparison.OrdinalIgnoreCase);
        }
    }
}
