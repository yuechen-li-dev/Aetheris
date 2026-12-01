using System.Text.Json.Serialization;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament;

// Language literal escaping and assembly geometry hashing also run in NativeAOT hosts.
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(AssemblyGeometrySignature))]
internal partial class FirmamentJsonContext : JsonSerializerContext;
