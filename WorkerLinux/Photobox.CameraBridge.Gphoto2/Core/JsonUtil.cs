using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Photobox.CameraBridge.Gphoto2.Core;

internal static class JsonUtil
{
    public static T? LoadFile<T>(string path)
    {
        using var fs = File.OpenRead(path);
        var ser = new DataContractJsonSerializer(typeof(T));
        return (T?)ser.ReadObject(fs);
    }

    public static void WriteJson<T>(Stream output, T obj)
    {
        var ser = new DataContractJsonSerializer(typeof(T));
        ser.WriteObject(output, obj);
    }

    public static string ReadAllText(Stream input)
    {
        using var sr = new StreamReader(input, Encoding.UTF8);
        return sr.ReadToEnd();
    }
}
