<p align="center"><img src="assets/sofabuffers_logo.png" alt="SofaBuffers" height="140"></p>

# SofaBuffers

<b>Structured Objects For Anyone</b><br>
<i>... so optimized, feels amazing.</i>

[Would you like to know more?](https://github.com/sofa-buffers)

## SofaBuffers C# library

[![CI](https://github.com/sofa-buffers/corelib-cs/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/sofa-buffers/corelib-cs/actions/workflows/ci.yml)
[![Coverage](https://img.shields.io/endpoint?url=https%3A%2F%2Fraw.githubusercontent.com%2Fsofa-buffers%2Fcorelib-cs%2Fbadges%2Fcoverage.json)](https://github.com/sofa-buffers/corelib-cs/actions/workflows/ci.yml)
[![Branches](https://img.shields.io/endpoint?url=https%3A%2F%2Fraw.githubusercontent.com%2Fsofa-buffers%2Fcorelib-cs%2Fbadges%2Fbranches.json)](https://github.com/sofa-buffers/corelib-cs/actions/workflows/ci.yml)
[![Docs](https://img.shields.io/badge/docs-API-blue)](https://sofa-buffers.github.io/corelib-cs/)

[GitHub repository](https://github.com/sofa-buffers/corelib-cs)

A **dependency-free**, **allocation-light**, **streaming** C# implementation of the
SofaBuffers (*Sofab*) serialization format. Messages of any size are written and read through
small buffers, and the bytes are identical to every other SofaBuffers library.

It is the runtime for **generated code**: [`sofabgen`](https://github.com/sofa-buffers/generator) emits one class per
message that calls the primitives here. The wire format is specified in the [SofaBuffers documentation](https://github.com/sofa-buffers/documentation).

### Requirements

- **To use the package:** .NET 8 or later. .NET 8 and 9 use the `net8.0` build; both are out
  of support, so prefer .NET 10 or later. CI also runs the tests on the newest .NET.
- **To build the repository:** the .NET 10 SDK and the .NET 8 runtime.

### Dependencies

None, only the .NET base class library. No reflection and no runtime code generation, so it
works with trimming and Native AOT.

### Feature flags

None. The build always contains the full format, and strings are always checked.

### Packaging

The NuGet package is `SofaBuffers.Corelib`, the assembly `SofaBuffers.dll`, the namespace
`sofab`.

```sh
dotnet add package SofaBuffers.Corelib
```

## Why this design

| Goal | How |
|------|-----|
| Streaming **out** | `OStream` writes into a small caller buffer and calls a `FlushSink` whenever it fills, so a message can exceed the buffer, and even RAM. |
| Streaming **in** | `IStream.Feed` takes chunks of any size; large payloads arrive in pieces. |
| No unnecessary copies | The encoder writes straight into your buffer; string and blob payloads are passed on as a range of the input chunk. |
| No per-field allocation | State lives in caller buffers and two small objects; scalars stay primitive, no boxing. |
| Small footprint | No dependencies, no reflection, no runtime code generation. |
| Type safety | One typed write and one typed callback per field kind. |
| Canonical output in one pass | `WriteSequenceBeginLazy` holds a sequence header back until the sequence has content. |
| Reserve-offset | `new OStream(buf, offset)` leaves room at the front for a protocol header. |
| Cross-language compatibility | Floats are little-endian by explicit conversion; the shared conformance vectors run in the test suite. |

## Usage

Errors are thrown as `SofabException` (an `IOException`); `SofabException.Error` is the cause.

### Serialize

```csharp
using sofab;

byte[] buf = new byte[64];
var os = new OStream(buf);
os.WriteUnsigned(1, 42);
os.WriteSigned(2, -7);
os.WriteString(3, "hi");
int used = os.BytesUsed;        // bytes written to the buffer
```

- **`WriteString`** refuses an unpaired surrogate with `Argument`; `WriteString(id, text,
  maxlen)` also refuses more than `maxlen` UTF-8 bytes. Nothing is written in either case.
- **`WriteFixlen(id, data, from, length, subtype)`** writes a raw field. An undefined subtype
  or a wrong length for a float is refused with `Argument`.
- **NaN** is always written as `0x7FC00000` (`fp32`) or `0x7FF8000000000000` (`fp64`). Its
  sign and payload are lost.

### Serialize stream

Give `OStream` a `FlushSink`: each full buffer goes to the sink, and writing resumes at the
buffer's start. `Stream.Write` is a `FlushSink`:

```csharp
using System.IO;
using sofab;

byte[] scratch = new byte[16];                 // tiny buffer
using var outStream = new MemoryStream();      // or a socket / file
FlushSink sink = outStream.Write;              // (data, offset, length)
var os = new OStream(scratch, 0, sink);
for (int i = 0; i < 1000; i++)
    os.WriteUnsigned(i, (ulong)i);
os.Flush();                                    // push the tail
```

A sink may also *take* the buffer. It then installs a replacement with `BufferSet` before it
returns; the offset given there reserves header room in the next flushed unit:

```csharp
byte[] a = new byte[512], b = new byte[512];   // two packet buffers
OStream os = null!;
FlushSink sink = (data, offset, length) =>
{
    Stamp(data, length);                       // fill the 3 reserved header bytes
    transport.Send(data, length);              // takes ownership of `data`
    os.BufferSet(ReferenceEquals(data, a) ? b : a, 3);  // reserve the next header
};
os = new OStream(a, 3, sink);                  // first packet's header room
```

### Nested sequences

Open a nested message with `WriteSequenceBeginLazy`; its header is written together with the
first field inside:

```csharp
os.WriteSequenceBeginLazy(4);
os.WriteSigned(1, -3);         // 26 — the first child commits the held-back header,
                               // 09 05 — then the child itself (id 1, zigzag(-3) = 5)
os.WriteSequenceEnd();         // 07 — the frame is on the wire

os.WriteSequenceBeginLazy(5);
os.WriteSequenceEnd();         // nothing: header and end marker both dropped

os.WriteSequenceBeginLazy(0);
os.WriteSequenceEndKeep();     // 06 07 — the frame is forced out even when empty
```

The closer depends on the position in the schema, not on the value:

| Position | Closer |
|---|---|
| `struct` / `union` field, array field | `WriteSequenceEnd` |
| `struct`, `union` or array **inside** an array | `WriteSequenceEndKeep` |
| array field that is empty but has a non-empty default | `WriteSequenceEndKeep` |

### Deserialize

Implement `IVisitor` and override only the field kinds you need; other fields are skipped.

```csharp
using sofab;

class My : IVisitor
{
    public ulong A;
    public long  B;
    public void Unsigned(int id, ulong v) { if (id == 1) A = v; }
    public void Signed(int id, long v)    { if (id == 2) B = v; }
    // Fp32, Fp64, String, Blob, ArrayBegin, SequenceBegin, ... as needed
}

var sink = new My();
new IStream().Feed(buf, 0, used, sink);
```

| `IVisitor` member | Called |
|---|---|
| `FixlenBegin(id, subtype, total)` | at the length of a string, blob or float, before its payload |
| `ArrayBegin(id, kind, count)` | at the element count of an array; its elements then arrive one call each |
| `Fp32Array(id, count)`, `Fp64Array(id, count)` | after `ArrayBegin` of a float array: return an array to have it filled without a call per element, or `null` |

`count` and `total` come from the sender: check them before you allocate. `String` payloads
arrive as raw bytes; `Utf8.Decode` checks them and builds the `string`.

### Deserialize stream

```csharp
using sofab;

var iss = new IStream();
var sink = new My();
byte[] chunk = new byte[16];
int n;
DecodeStatus status = DecodeStatus.Complete;
while ((n = inStream.Read(chunk, 0, chunk.Length)) > 0)
    status = iss.Feed(chunk, 0, n, sink);      // decode this slice
// status is Complete if the bytes ended at a field boundary, or Incomplete if
// the stream stopped inside a field / with an open sequence.
```

| Outcome | Meaning |
|---|---|
| `Complete` | the bytes end at a field boundary |
| `Incomplete` | the bytes end inside a field or an open sequence; feed more, or treat it as truncation at the end of input |
| `SofabException` with `InvalidMessage` | malformed message |
| `SofabException` with `LimitExceeded` | a [receiver limit](#receiver-limits) was exceeded |
| `SofabException` with `Argument` | a destination is too short, or a limit is missing |

There is no finish step. After an exception the `IStream` stays closed; decode the next
message with a new one.

### Code generator

`sofabgen --lang csharp` emits one class per message:

| generated member | what it is |
|---|---|
| `Serialize(OStream os)` | streaming out: chains the `OStream` writes for this message's fields, and nothing else |
| `Encode()` | one-shot: `Serialize` into a `MaxSize` buffer, hand back exactly the bytes used |
| `Decode(byte[])` | one-shot: build the object from a complete message |
| `TryDecode(byte[], out T)` | the same, returning the `DecodeStatus` instead of discarding it |
| `Decoder` | streaming in: `new T.Decoder()` holds an `IStream` and takes chunks of any size through `Feed` |

A hand-written stand-in, condensed to one field pair:

```csharp
using sofab;

// generated by: sofabgen --lang csharp
public sealed class Point
{
    public long X, Y;
    public const int MaxSize = 32;

    public void Serialize(OStream os) { os.WriteSigned(1, X); os.WriteSigned(2, Y); }

    public byte[] Encode()
    {
        var buf = new byte[MaxSize];
        var os = new OStream(buf);
        Serialize(os);
        var outp = new byte[os.BytesUsed];
        Array.Copy(buf, outp, os.BytesUsed);
        return outp;
    }

    public static Point Decode(byte[] data)
    {
        var m = new Point();
        new IStream().Feed(data, 0, data.Length, new Visitor(m));
        return m;
    }

    public static DecodeStatus TryDecode(byte[] data, out Point msg)
    {
        msg = new Point();
        return new IStream().Feed(data, 0, data.Length, new Visitor(msg));
    }

    // The per-field hook the corelib's decoder calls: one switch over the id.
    private sealed class Visitor : IVisitor
    {
        private readonly Point _m;
        public Visitor(Point m) => _m = m;
        public void Signed(int id, long v)
        {
            switch (id) { case 1: _m.X = v; break; case 2: _m.Y = v; break; }
        }
    }

    public sealed class Decoder
    {
        private readonly Point _m = new Point();
        private readonly IStream _is = new IStream();
        private readonly Visitor _v;
        public Decoder() => _v = new Visitor(_m);
        public DecodeStatus Feed(byte[] chunk, int off, int len) => _is.Feed(chunk, off, len, _v);
        public Point Message => _m;
    }
}
```

One-shot:

```csharp
var p = new Point { X = 3, Y = 4 };
byte[] wire = p.Encode();              // 09 06 11 08
Point got = Point.Decode(wire);        // got.X == 3, got.Y == 4
```

Streaming, with a `FlushSink` and a buffer smaller than the message:

```csharp
using System.IO;

using var outStream = new MemoryStream();                     // or a socket / file
var os = new OStream(new byte[Sofab.MinOutputBuffer], 0, outStream.Write);
p.Serialize(os);                                              // fields only
os.Flush();                                                   // push the tail
// outStream.ToArray() is byte-for-byte p.Encode(), through a one-byte buffer

var dec = new Point.Decoder();
DecodeStatus st = DecodeStatus.Complete;
for (int i = 0; i < wire.Length; i++)
    st = dec.Feed(wire, i, 1);                                // one byte at a time
// st == DecodeStatus.Complete -- the bytes ended on a field boundary (§5.2);
// dec.Message.X == 3, dec.Message.Y == 4
```

### Generated-code support layer

Public helpers that generated code calls from its visitor. The codec itself never uses them.

| Symbol | Purpose |
|---|---|
| `Seq.PlaceElem` | put a `string` or `blob` element at the index given by its id |
| `Seq.ReserveElem` | create the slot of a `struct`, `union` or nested-array element |
| `Seq.ReserveRow` | create a matrix row |
| `Seq.CheckIndex` | check an element index without creating anything |
| `Seq.EnsureCap`, `Seq.ArrayInitCap` | grow an array as its elements arrive; the first reservation |
| `PayloadAcc` | join a `string` / `blob` payload that arrives in pieces |
| `Utf8.Decode` | validate UTF-8 bytes and build the `string` |
| `FloatBits.BitsEqual` | compare two float arrays bit by bit: `-0.0` differs from `0.0`, and a NaN equals only the same NaN |

```csharp
private readonly PayloadAcc _acc = new();

public void String(int id, int total, int offset, byte[] data, int co, int cl)
{
    // MaxDynStringLen is generated code's number; this library holds none.
    string? s = _acc.String(total, offset, data, co, cl, MaxDynStringLen);
    if (s is not null) { /* route s to its field */ }
}
```

### Receiver limits

The library has no built-in limits; the caller passes them in. Each `Seq` call takes the
schema's `count` (`cap`, negative if there is none) and the configured limit (`rcap`).

| sofabgen option | Checked in |
|---|---|
| `max_dyn_string_len` | `PayloadAcc.String` |
| `max_dyn_blob_len` | `PayloadAcc.Blob` |
| `max_dyn_array_count` | `Seq.PlaceElem`, `ReserveElem`, `ReserveRow`, `CheckIndex`; generated code for the element count of a numeric array |

| Error | Meaning |
|---|---|
| `InvalidMessage` | a limit from the schema was exceeded |
| `LimitExceeded` | a configured limit was exceeded |
| `Argument` | the configured limit is needed, but negative |

## Memory handling

| Buffer | Owner | Must stay valid |
|---|---|---|
| Output `byte[]` | caller | until the message is read or flushed |
| Bytes handed to a `FlushSink` | caller | until the sink returns; copy them, or take the buffer |
| Input chunk | caller | during the `Feed` call |
| `String` / `Blob` piece in a callback | caller (a range of the input chunk) | until the callback returns; copy what you keep |
| Array from `Fp32Array` / `Fp64Array` | caller | until the array is complete |

- **Output buffer.** The library never allocates or grows it. Without a sink, a full buffer
  raises `BufferFull`. A sink only ever receives memory inside the installed buffer.
- **`MIN_OUTPUT_BUFFER` is `1`** (`Sofab.MinOutputBuffer`). It applies to
  `buffer.Length - offset` of a buffer installed with a sink; a smaller one is refused with
  an `ArgumentOutOfRangeException` at the constructor or `BufferSet`. Without a sink there is
  no minimum.
- **Offset.** It applies to one installation. After a flush without `BufferSet`, writing
  resumes at offset 0 of the same buffer.
- **No wire value decides an allocation in the codec.** `OStream` and `IStream` allocate in
  their constructors only, and there is no library-owned buffer for a field cut by a chunk
  boundary. Decoded values land in your visitor or in the array it returns.
- **The support layer allocates** on behalf of generated code: `Seq`, `PayloadAcc`, `Utf8`.

## Build & test

```bash
dotnet build SofaBuffers.sln -c Release     # library, tests and benchmarks
dotnet test  SofaBuffers.sln                # all tests, on .NET 8 and .NET 10
./coverage.sh                               # coverage report
```

Add `-f net8.0` or `-f net10.0` to use one framework only. The tests are in
`tests/SofaBuffers.Tests/` and include the shared conformance vectors from `assets/`; the run
prints how many vectors and checks it executed.

CI also runs the tests on a big-endian machine (s390x, emulated).

## Benchmarks

```bash
dotnet run -c Release --project bench/SofaBuffers.Bench -f net10.0 -- perf    # CPU time per operation
dotnet run -c Release --project bench/SofaBuffers.Bench -f net10.0 -- bench   # throughput in MB/s
bash bench/run_callgrind.sh                                                   # instructions per operation (needs valgrind)
WORKLOADS=encode_composite bash bench/run_callgrind.sh                        # one workload
```

Workloads and output format are the same for every SofaBuffers library ([BENCH_SPEC](https://github.com/sofa-buffers/documentation/blob/main/BENCH_SPEC.md)). The
instruction counts do not depend on the machine's speed; the other two do.
The `blob 1MB` rows mostly measure memory bandwidth. Compare them with each other only.

Results for all languages are in the [arena](https://github.com/sofa-buffers/arena).
