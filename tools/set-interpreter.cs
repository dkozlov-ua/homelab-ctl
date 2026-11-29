#:property PublishAot=false
// set-interpreter.cs - point a Linux executable at another dynamic loader (its ELF PT_INTERP), in place.
//
//   dotnet run tools/set-interpreter.cs -- <elf file> <loader path>
//
// package-agent.ps1 uses it for the NAS agent: QTS's C library (glibc 2.23) is older than .NET 10 needs, so the
// agent is built for musl and ships Alpine's musl loader. The loader QTS would look for, /lib/ld-musl-aarch64.so.1,
// isn't there (and /lib is QTS's), so the agent asks for /tmp/.hlc/ld instead, which hlc-agent.sh links to the
// shipped loader as root at each start. Run through the loader instead (ld-musl ./agent), the single-file .NET host
// would read its bundle from the loader's file, so the interpreter has to be the executable's own.
//
// The new path must fit where the old one is (it doesn't move anything): what's left is filled with zeros.

using System.Buffers.Binary;
using System.Text;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: set-interpreter.cs <elf file> <loader path>");
    return 2;
}

var (file, loader) = (args[0], args[1]);
var elf = File.ReadAllBytes(file);
if (elf.Length < 64 || elf[0] != 0x7F || elf[1] != 'E' || elf[2] != 'L' || elf[3] != 'F' || elf[4] != 2 || elf[5] != 1)
{
    Console.Error.WriteLine($"{file} isn't a 64-bit little-endian ELF file");
    return 1;
}

var programHeaders = (long)BinaryPrimitives.ReadUInt64LittleEndian(elf.AsSpan(0x20));
var entrySize = BinaryPrimitives.ReadUInt16LittleEndian(elf.AsSpan(0x36));
var count = BinaryPrimitives.ReadUInt16LittleEndian(elf.AsSpan(0x38));
const uint PtInterp = 3;

for (var i = 0; i < count; i++)
{
    var header = elf.AsSpan((int)(programHeaders + i * entrySize));
    if (BinaryPrimitives.ReadUInt32LittleEndian(header) != PtInterp) continue;

    var offset = (int)BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
    var size = (int)BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
    var old = Encoding.ASCII.GetString(elf, offset, size).TrimEnd('\0');
    var bytes = Encoding.ASCII.GetBytes(loader);
    if (bytes.Length + 1 > size)
    {
        Console.Error.WriteLine($"{loader} doesn't fit in place of {old} ({size - 1} characters at most)");
        return 1;
    }

    elf.AsSpan(offset, size).Clear();
    bytes.CopyTo(elf, offset);
    File.WriteAllBytes(file, elf);
    Console.WriteLine($"{Path.GetFileName(file)}: interpreter {old} -> {loader}");
    return 0;
}

Console.Error.WriteLine($"{file} has no interpreter (it is static, or not an executable)");
return 1;
