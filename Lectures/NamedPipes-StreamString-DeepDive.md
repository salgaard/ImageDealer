# Named Pipes & Stream Framing: A Deep Dive

## Why Named Pipes Are the Right Choice for This Use Case

### The use case

ImageDealer is a Windows Service running in the background — processing images, managing folders, controlling auto mode. The WPF app is a local control panel for it — sending commands, receiving live status updates, displaying state. Both processes live on the same machine. No network, no internet, no remote access. Just two processes on one machine that need to talk.

This specific combination of constraints — **local only**, **same machine**, **one service to one UI**, **bidirectional**, **persistent connection**, **low latency** — is exactly what named pipes were designed for. Every alternative carries overhead that this use case simply does not need.

---

### The alternatives and why they fall short

#### TCP sockets / HTTP / REST

TCP is designed for **network communication** between machines. When both processes are on the same machine, using TCP means:

- Every message travels down through the network stack, gets a TCP header attached (20 bytes), an IP header attached (20 bytes), loops back through the loopback adapter (`127.0.0.1`), and travels back up the full stack on the receiving end
- The OS performs address resolution, port binding, and connection management designed for unreliable networks — retransmission logic, congestion control, windowing — none of which applies when both ends are on the same machine
- You need to pick a port, ensure it is free, and manage firewall rules
- HTTP adds even more overhead on top: verb parsing, header parsing, status codes, connection management — an entire document-transfer protocol layered on top of a transport protocol, for what is ultimately a simple command/response exchange between two local processes

For a REST API on localhost the overhead per request is in the range of microseconds of extra CPU time plus several hundred bytes of framing that carries no useful information for this use case. Named pipes skip the entire network stack. The kernel copies bytes directly between process memory regions.

#### gRPC

gRPC is excellent for service-to-service communication, especially across machines or in distributed systems. For a local Windows Service and its UI it introduces:

- Protocol Buffers schema definition and code generation
- The full HTTP/2 framing layer (binary, but complex)
- TLS negotiation overhead (even if disabled, the infrastructure is present)
- A significant dependency surface

The complexity is justified when you need cross-language interop, load balancing, or distributed tracing. For two C# processes on one machine it is using a freight train to deliver a letter next door.

#### WCF (Windows Communication Foundation)

WCF does actually support named pipes as a transport via `NetNamedPipeBinding` and is a legitimate choice. The cost is the WCF infrastructure itself — service contracts, proxies, the configuration model, and a heavyweight runtime. It solves the same problem we solve manually, but with significantly more machinery surrounding it. Our implementation is lighter, fully async from top to bottom with modern .NET primitives, and has zero configuration surface.

#### Memory-mapped files

Memory-mapped files give the highest possible throughput for large data transfers between processes — you are literally sharing a region of physical RAM. The cost is that you have to implement synchronization yourself. There is no built-in concept of one side waiting for the other, no backpressure, no connection state. You need mutexes or semaphores to signal reads and writes. For a command/response protocol with push notifications this is the wrong primitive — you would end up reimplementing most of what named pipes give you for free.

#### Named pipes in message mode

Windows named pipes offer a `Message` transmission mode where the OS itself handles framing — each write is delivered as a discrete message. We use `Byte` mode and do our own framing with `StreamString` instead, for two reasons. First, message mode has a maximum message size limit that varies by Windows version and configuration. Second, `Byte` mode with explicit framing is portable — `StreamString` would work identically over a TCP socket, a Unix domain socket, or any other `Stream`, which matters for testability and future flexibility.

---

### Why named pipes win for this use case

#### Kernel-mode data transfer

When both endpoints are on the same machine, the Windows kernel does not copy bytes through a network stack. It copies them directly between the virtual memory spaces of the two processes through the kernel pipe buffer. This is sometimes called a **zero-copy** path — the data moves once, from the writer's buffer into the kernel, and once more from the kernel into the reader's buffer. No IP headers, no TCP sequence numbers, no checksum computation.

#### No loopback network overhead

TCP on localhost still goes through the full Winsock stack, the TCP/IP driver, and the loopback adapter even though no physical network is involved. Named pipes bypass all of this entirely. The call path is: userspace `WriteAsync` → kernel pipe driver → userspace `ReadAsync` on the other end. Three steps instead of a dozen.

#### Persistent connection — no per-request overhead

HTTP and REST are stateless by nature. Every request involves a connection handshake (or connection reuse logic), header serialization on the sender, header parsing on the receiver, and routing logic. Our named pipe connection is established once and stays open for the lifetime of the session. After the initial `ConnectAsync` handshake, every subsequent message is just bytes on an open stream — no setup cost per message whatsoever.

#### Backpressure built in

The kernel pipe buffer provides automatic backpressure at the OS level. If the service produces status updates faster than the UI can consume them, the kernel pauses the writer automatically. No queue depth management, no explicit flow control, no dropped messages. This is handled below the application layer for free.

#### Windows security model for free

Named pipes inherit Windows security. The server can restrict which users or processes are allowed to connect using standard Windows ACLs. The `TokenImpersonationLevel.Impersonation` setting on the client allows the server to verify the caller's identity without any additional authentication code. You get process-level access control that a raw TCP socket on localhost does not provide — anything on the machine can connect to a localhost TCP port, but a named pipe respects Windows permissions.

#### Latency comparison in practice

For a concrete sense of the difference, approximate round-trip latencies for local IPC on a modern Windows machine:

| Transport | Approximate round-trip latency |
|---|---|
| Named pipe | ~5–20 µs |
| TCP loopback | ~50–200 µs |
| HTTP/1.1 loopback | ~200–500 µs |
| gRPC loopback | ~300–800 µs |

Named pipes are consistently 10–40x lower latency than TCP loopback for small messages. For a status poll that fires every few seconds this difference is irrelevant. But for a push notification that should appear instantly when the service state changes, or for a command that needs to feel synchronous to the user, it compounds meaningfully.

#### The overhead that remains

Named pipes are not zero overhead. The kernel memory copy still happens, and the pipe driver still does work. Our `StreamString` adds two reads per message (header then body) and one allocation per write (the frame buffer). `PipeProtocol` adds JSON serialization and deserialization. These are the unavoidable costs of the design.

The JSON overhead is actually the dominant cost in this stack — far more expensive than the pipe transport itself. If profiling ever showed IPC as a bottleneck, the first optimization would be replacing JSON with a binary format like MessagePack, not replacing the pipe transport. The pipe is already as fast as local IPC gets on Windows.

---

### Summary

| Requirement | Named pipe | TCP/HTTP | gRPC | Memory-mapped |
|---|---|---|---|---|
| Local only | ✓ optimal | ✓ works | ✓ works | ✓ optimal |
| Persistent connection | ✓ native | requires keep-alive | ✓ native | manual |
| Push notifications | ✓ native | requires polling or websocket | ✓ native | manual |
| Backpressure | ✓ automatic | ✓ automatic | ✓ automatic | manual |
| Windows security | ✓ built-in | manual | manual | manual |
| No port management | ✓ | needs free port + firewall | needs free port + firewall | ✓ |
| Bypasses network stack | ✓ | ✗ | ✗ | ✓ |
| Complexity | low | medium | high | high |

Named pipes are the highest-performance, lowest-complexity, most secure option for bidirectional persistent IPC between two processes on the same Windows machine. Every other option either introduces network stack overhead that serves no purpose locally, requires significant infrastructure for a problem that does not need it, or shifts synchronization complexity onto the application layer.

---

## The Fundamental Problem: Streams Have No Memory

A named pipe is a tube of bytes. When you call `WriteAsync`, you push bytes in. When the other end calls `ReadAsync`, bytes come out. That is the entire contract — no structure, no boundaries, no concept of messages.

This becomes a problem immediately. Imagine a server sends two JSON responses back to back:

```
{"id":"abc","type":1,"payload":"hello"}{"id":"xyz","type":1,"payload":"world"}
```

The client calls `ReadAsync` and asks for up to 4096 bytes. It might get all of it in one shot — a continuous blob with no indication of where the first message ends and the second begins. Or it might only get the first 20 bytes because the OS scheduler paused the server mid-write. The stream gives you no guarantees about how bytes are chunked on the receiving end.

This is called the **framing problem**, and every protocol that runs over a raw stream has to solve it. HTTP solves it with blank lines and `Content-Length` headers. TLS solves it with record headers. Our `StreamString` solves it with a 2-byte length prefix.

---

## What a Named Pipe Actually Is

A named pipe is an OS-managed byte channel between two processes, identified by a name rather than a port number. On Windows, pipe names follow the path convention:

```
\\.\pipe\my-pipe-name
```

The OS creates a virtual file in its pipe filesystem. One process opens the write end (server), another opens the read end (client), and the kernel shuttles bytes between them through an in-memory buffer.

Because `NamedPipeServerStream` and `NamedPipeClientStream` both implement `Stream`, the pipe looks identical to a file, a network socket, or a memory stream from your code's perspective. `StreamString` doesn't know or care that the underlying `Stream` is a pipe — it just calls `ReadAsync` and `WriteAsync`. That is the abstraction working correctly.

---

## The Two Sides: Server and Client

Named pipes are asymmetric at creation. One side creates and owns the pipe, the other connects to it. After the handshake, both sides have an identical bidirectional `Stream` and the asymmetry disappears entirely.

```
Process A (Windows Service)          Process B (WPF App)
────────────────────────────         ────────────────────
NamedPipeServerStream                NamedPipeClientStream
  "imagedealerpipe"          ←→        "imagedealerpipe"
        ↕                                    ↕
   StreamString                         StreamString
        ↕                                    ↕
   PipeProtocol                         PipeProtocol
```

### Server Side

```csharp
using var pipe = new NamedPipeServerStream(
    "imagedealerpipe",
    PipeDirection.InOut,             // both read and write
    maxNumberOfServerInstances: 1,   // only one client at a time
    PipeTransmissionMode.Byte,       // raw byte stream
    PipeOptions.Asynchronous);       // required for async/await

await pipe.WaitForConnectionAsync(stoppingToken);
```

`PipeOptions.Asynchronous` is critical. Without it, `ReadAsync` and `WriteAsync` fall back to blocking synchronous I/O on a thread pool thread, defeating the entire async model and wasting threads.

`PipeTransmissionMode.Byte` means the pipe is a raw stream. Windows also offers `Message` mode where the OS itself handles framing, but it has size limits and less portability. We do our own framing with `StreamString` so `Byte` mode is the correct choice.

After creation the pipe exists in the OS but no one is connected yet. `WaitForConnectionAsync` parks the server without occupying a thread until a client connects. When it returns, the pipe is live and bidirectional.

### Client Side

```csharp
using var pipe = new NamedPipeClientStream(
    ".",                              // server name — "." means local machine
    "imagedealerpipe",                // must match server's pipe name exactly
    PipeDirection.InOut,
    PipeOptions.Asynchronous,
    TokenImpersonationLevel.Impersonation);

await pipe.ConnectAsync(stoppingToken);
```

`TokenImpersonationLevel.Impersonation` is a Windows security setting. When the server receives a connection it can optionally impersonate the client's Windows identity, which is useful if the server needs to access files or resources on behalf of the client user. Specifying it on the client side is the standard safe default even when you do not actively use impersonation.

After `ConnectAsync` returns, both processes have a live `Stream` pointing at each other.

---

## The Kernel Buffer in the Middle

This is the part most explanations skip. When you call `WriteAsync` on a pipe, the bytes do not teleport to the other process instantly. They go into a kernel buffer — an in-memory region managed entirely by the OS:

```
Server process                  Kernel                    Client process
──────────────                  ──────                    ──────────────
WriteAsync(frame)  ──→  [kernel pipe buffer]  ──→  ReadAsync reads here
                         ↑ OS manages this ↑
```

The kernel buffer has a default size of around 4KB on Windows. If the server writes faster than the client reads and the buffer fills up, `WriteAsync` on the server will pause — yielding the thread back to the pool — until the client drains some bytes. This is called **backpressure** and it is automatic. The pipe handles it without any code on your part.

`FlushAsync` after each write tells the kernel to push whatever is in its buffer to the other end immediately, rather than waiting for the buffer to fill. For a named pipe this is generally a no-op since pipe writes are immediate, but it is correct practice and ensures bytes actually leave the sending process.

---

## The Length-Prefix Framing Protocol

The contract `StreamString` enforces is simple:

```
┌──────────────────┬────────────────────────────────┐
│  2 bytes: length │  N bytes: UTF-8 encoded string  │
└──────────────────┴────────────────────────────────┘
```

Every message sent over the pipe in either direction is always preceded by exactly 2 bytes that tell the reader how many bytes follow. The reader always performs two reads: first the 2-byte header to learn the length, then exactly that many bytes for the body.

Because the receiver always knows exactly how many bytes to wait for, there is no ambiguity. Two messages back to back are unambiguous:

```
[0x00][0x26]{"id":"abc"...}[0x00][0x26]{"id":"xyz"...}
 ↑ length=38 ↑ 38 bytes     ↑ length=38 ↑ 38 bytes
```

---

## Why `ReadAsync` Alone Is Not Enough

`Stream.ReadAsync(buffer, offset, count)` means *read up to `count` bytes* — not exactly `count`. The return value tells you how many bytes were actually read, and it can be anywhere from 1 to `count`.

The OS network and pipe stack delivers data in chunks based on its own internal buffers and scheduling. You have no control over it. This code is therefore broken:

```csharp
var buffer = new byte[300];
await stream.ReadAsync(buffer, 0, 300, ct); // might only read 150 bytes
```

You would silently get a truncated message, and the next read would start in the middle of the previous one. Everything corrupts from that point forward.

`Stream.ReadExactlyAsync` (built into .NET 7+) loops until the buffer is completely filled:

```csharp
// What ReadExactlyAsync does internally:
int offset = 0, remaining = buffer.Length;
while (remaining > 0)
{
    int n = await stream.ReadAsync(buffer, offset, remaining, ct);
    if (n == 0) throw new EndOfStreamException(); // pipe closed mid-read
    offset    += n;
    remaining -= n;
}
```

It might take one read or it might take ten. The caller does not care. They get their exact bytes or an exception. If the pipe closes before the full buffer is received, `EndOfStreamException` is thrown — because a partial message is an error, not a valid empty result.

---

## Endianness: What It Is and Why It Matters

A 2-byte integer can be stored in memory two different ways. Take the number `300`.

In binary, 300 is: `0000_0001 0010_1100` — two bytes: `0x01` and `0x2C`.

**Big-endian** (network byte order) — most significant byte first:
```
byte[0] = 0x01   (high byte)
byte[1] = 0x2C   (low byte)
```

**Little-endian** (x86/x64 native) — least significant byte first:
```
byte[0] = 0x2C   (low byte)
byte[1] = 0x01   (high byte)
```

If the writer uses one convention and the reader uses the other, `300` becomes `0x2C01` = **11265** on the receiving end. Silent data corruption with no error thrown.

### Manual bit shifting (the old way)

```csharp
// Write:
byte hi = (byte)(buffer.Length >> 8);    // shift right 8 bits → isolate high byte
byte lo = (byte)(buffer.Length & 0xFF);  // mask to 8 bits → isolate low byte

// Read:
int len = (lengthBytes[0] << 8) + lengthBytes[1];
// shift high byte left 8 positions, add low byte
```

For the number `300`:
- `300 >> 8` = `1` → hi = `0x01`
- `300 & 0xFF` = `44` → lo = `0x2C`
- Read back: `(0x01 << 8) + 0x2C` = `256 + 44` = `300` ✓

### `BinaryPrimitives` (the correct way)

```csharp
BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)body.Length);
int length = BinaryPrimitives.ReadUInt16BigEndian(header);
```

`BinaryPrimitives` is a zero-allocation static class in `System.Buffers.Binary` purpose-built for exactly this. It operates on `Span<byte>` directly so it makes no heap allocations. On little-endian CPUs (all modern x86/x64 machines), the JIT emits a single `BSWAP` CPU instruction to swap the byte order. The intent is also explicit in the method name — there is no ambiguity about which convention is being used.

### Why big-endian specifically

Big-endian is the **network byte order** convention used by virtually every wire protocol: TCP/IP, HTTP, DNS, TLS. It was chosen because when you look at bytes left to right in memory, the number reads naturally — the big part comes first, just like decimal numbers written on paper. We use it here because it is the universal convention. If you ever need to interop with another tool or swap the transport, big-endian is what everything expects.

---

## UTF-8 vs UTF-16 for JSON

`Encoding.Unicode` is UTF-16 LE — Windows' native internal string format. Every ASCII character costs 2 bytes:

```
'{'  →  0x7B 0x00   (UTF-16 LE)
'{'  →  0x7B        (UTF-8)
```

A 500-character JSON message costs 1000 bytes over UTF-16 and 500 bytes over UTF-8. Since all messages are JSON — which is defined as ASCII-safe — UTF-8 always wins.

The 2-byte length header caps messages at `ushort.MaxValue` = 65,535 **bytes**. With UTF-16 that is roughly 32,767 characters maximum. With UTF-8 for ASCII content it is roughly 65,535 characters — double the headroom for the same header size.

---

## The Single-Buffer Write Optimization

The naive approach writes the header and body separately:

```csharp
await _stream.WriteAsync(new[] { hi, lo }, 0, 2, ct);         // syscall 1
await _stream.WriteAsync(buffer, 0, buffer.Length, ct);        // syscall 2
```

Two separate `WriteAsync` calls mean two separate kernel transitions. On a named pipe each call can flush to the kernel independently. The reader might receive the 2-byte header in one `ReadAsync` and then have to wait for a second call to get the body. While `ReadExactlyAsync` handles this correctly, it is unnecessary round-trips and syscalls.

The correct approach builds one contiguous frame:

```csharp
var frame = new byte[2 + body.Length];
BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)body.Length);
body.CopyTo(frame, 2);

await _stream.WriteAsync(frame, ct);   // one syscall, one atomic write
```

One allocation, one syscall, one kernel write. The entire message — header and body together — arrives at the receiver as a single unit.

---

## Where StreamString Enters the Stack

Immediately after connection on both sides, the raw pipe stream is wrapped:

```csharp
// Server:
await pipe.WaitForConnectionAsync(stoppingToken);
var ss = new StreamString(pipe);

// Client:
await pipe.ConnectAsync(stoppingToken);
var ss = new StreamString(pipe);
```

From this point forward neither side ever calls `pipe.ReadAsync` or `pipe.WriteAsync` directly. All reads and writes go through `ss`, which handles framing transparently. The pipe and `StreamString` are deliberately kept separate:

- The server and client manage pipe **lifetime** — creating, connecting, disconnecting, reconnecting
- `StreamString` manages **framing** — reading and writing discrete messages
- The `using var pipe` block disposes the pipe when the connection ends; `StreamString` does not need to know about that at all

This is the single responsibility principle applied at the I/O layer.

---

## A Complete Round Trip, Byte by Byte

Tracing a full `"status"` request and response across the two processes.

### Client sends the request

```
1. PipeProtocol.Request("status") builds:
   PipeMessage { Id="a1b2", Type=Request, Payload="status" }

2. PipeProtocol.Serialize(...) produces JSON:
   {"id":"a1b2","type":0,"payload":"status"}    (40 UTF-8 bytes)

3. StreamString.WriteStringAsync:
   - Encodes to UTF-8:  40 bytes
   - Builds frame:      [0x00][0x28] + 40 bytes   (0x28 = 40)
   - WriteAsync sends 42 bytes to kernel buffer
   - FlushAsync
```

### Kernel delivers 42 bytes to server process

### Server reads and responds

```
1. ReadExactlyAsync(2 bytes)  →  [0x00, 0x28]
   ReadUInt16BigEndian         →  40

2. ReadExactlyAsync(40 bytes) →  the JSON bytes
   UTF8.GetString              →  {"id":"a1b2","type":0,"payload":"status"}

3. Json Deserialize              →  PipeMessage { Id="a1b2", Type=Request, Payload="status" }

4. ProcessCommand("status")   →  StatusResponse JSON  (~320 bytes)

5. PipeProtocol.Response("a1b2", statusJson):
   PipeMessage { Id="a1b2", Type=Response, Payload="<320 chars>" }

6. Json Serialize                  →  ~360 UTF-8 bytes
   Frame: [0x01][0x68] + 360 bytes   (0x168 = 360)
   WriteAsync sends 362 bytes
   FlushAsync
```

### Kernel delivers 362 bytes to client process

### Client reads and completes the pending command

```
1. ReadExactlyAsync(2 bytes)   →  [0x01, 0x68]
   ReadUInt16BigEndian          →  360

2. ReadExactlyAsync(360 bytes) →  JSON bytes
   UTF8.GetString               →  PipeMessage { Id="a1b2", Type=Response, Payload="..." }

3. msg.Id = "a1b2"
   _pending.TryRemove("a1b2", out tcs)
   tcs.TrySetResult(msg.Payload)

4. SendCommandAsync returns the status JSON to the caller
```

Two reads on each side. Zero ambiguity. Regardless of how the OS decided to chunk the bytes across the wire, `ReadExactlyAsync` reassembles them correctly every time.

---

## The Full Picture

```
┌─────────────────────────────────────────────────────────────┐
│                        Application Layer                     │
│           MainWindow  ←→  NamedPipeClient                   │
│           ExecuteAsync ←→  NamedPipeServer                  │
├─────────────────────────────────────────────────────────────┤
│                        Protocol Layer                        │
│    PipeMessage { Id, Type, Payload }  +  PipeProtocol       │
│    Correlation IDs — request/response matching by ID        │
│    Three message types: Request, Response, Push             │
├─────────────────────────────────────────────────────────────┤
│                        Framing Layer                         │
│    StreamString — 2-byte big-endian length prefix           │
│    Guarantees discrete message boundaries over a stream     │
├─────────────────────────────────────────────────────────────┤
│                        Transport Layer                       │
│    NamedPipeServerStream / NamedPipeClientStream            │
│    Raw byte stream — no message awareness                   │
├─────────────────────────────────────────────────────────────┤
│                        OS / Kernel                          │
│    Kernel pipe buffer — backpressure, delivery, buffering   │
└─────────────────────────────────────────────────────────────┘
```

Each layer has exactly one job and knows nothing about the layers above it. `StreamString` does not know about JSON. `PipeProtocol` does not know about pipes. `NamedPipeClient` does not know about byte encoding. This is what makes the system robust and each piece independently testable and replaceable.
