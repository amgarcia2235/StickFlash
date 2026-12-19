import Darwin
import Foundation

/// Writes an image onto a whole raw disk (`/dev/rdiskN`) with progress.
///
/// A raw disk belongs to root, so StickFlash asks macOS's own `authopen` to open it: authopen shows the
/// standard password dialog, opens the disk and passes the open file back over a socket (`-stdoutpipe`).
/// StickFlash then writes through that file itself, so it can show progress and stop on the first error.
/// This is how Raspberry Pi Imager and balenaEtcher write disks. Disk images the user attached are
/// opened directly, with no password.
public enum RawDisk {
    /// Bytes written so far and the total.
    public typealias Progress = (_ written: Int64, _ total: Int64) -> Void

    /// `end` is what to put at the very end of a disk of that size: an old GPT keeps its spare copy there.
    /// `readBack` compares the disk with the image before anything else can use it, and reports how far it is.
    public static func write(image: URL, to raw: String, end: (data: Data, size: Int64)? = nil, readBack: Progress? = nil, progress: Progress) throws {
        let fd = FileManager.default.isWritableFile(atPath: raw) ? Darwin.open(raw, O_RDWR) : try authorizedOpen(raw)
        guard fd >= 0 else { throw StickError.disk("Could not open \(raw): \(String(cString: strerror(errno))).") }
        defer { close(fd) }

        let source = try FileHandle(forReadingFrom: image)
        defer { try? source.close() }
        let total = (try FileManager.default.attributesOfItem(atPath: image.path)[.size] as? NSNumber)?.int64Value ?? 0
        let chunk = 4 << 20
        var written: Int64 = 0
        progress(0, total)
        while let data = try source.read(upToCount: chunk), !data.isEmpty {
            // Raw disks take whole 512-byte sectors only.
            var block = data
            if block.count % 512 != 0 { block.append(Data(count: 512 - block.count % 512)) }
            try block.withUnsafeBytes { buf in
                var offset = 0
                while offset < buf.count {
                    let n = Darwin.write(fd, buf.baseAddress! + offset, buf.count - offset)
                    if n < 0 {
                        if errno == EINTR { continue }
                        throw StickError.disk("Writing the stick failed after \(ByteCountFormatter.string(fromByteCount: written, countStyle: .decimal)): \(String(cString: strerror(errno))). The stick is only partly written: write it again before using it.")
                    }
                    offset += n
                }
            }
            written += Int64(data.count)
            progress(written, total)
        }
        if let end, end.size >= total + Int64(end.data.count) {
            let n = end.data.withUnsafeBytes { pwrite(fd, $0.baseAddress!, $0.count, end.size / 512 * 512 - Int64($0.count)) }
            guard n == end.data.count else {
                throw StickError.disk("Could not write the end of the stick: \(String(cString: strerror(errno))). Format it again before using it.")
            }
        }
        if fsync(fd) != 0 {
            throw StickError.disk("The stick did not confirm the write (\(String(cString: strerror(errno)))). Write it again before using it.")
        }
        guard let readBack else { return }
        try source.seek(toOffset: 0)
        var at: Int64 = 0
        var buffer = [UInt8](repeating: 0, count: chunk)
        while let data = try source.read(upToCount: chunk), !data.isEmpty {
            var got = 0
            while got < data.count {
                let n = buffer.withUnsafeMutableBytes { pread(fd, $0.baseAddress! + got, (data.count + 511) / 512 * 512 - got, at + Int64(got)) }
                if n < 0, errno == EINTR { continue }
                guard n > 0 else { throw StickError.verify(["Could not read the stick back: \(String(cString: strerror(errno)))."]) }
                got += n
            }
            guard data.elementsEqual(buffer.prefix(data.count)) else { throw StickError.verify(["What the stick holds isn't what was written. It may be worn out."]) }
            at += Int64(data.count)
            readBack(at, total)
        }
    }

    /// Runs `authopen -stdoutpipe -o O_RDWR <raw>` and receives the open file descriptor it sends back.
    static func authorizedOpen(_ raw: String) throws -> Int32 {
        var pair: [Int32] = [-1, -1]
        guard socketpair(AF_UNIX, SOCK_STREAM, 0, &pair) == 0 else {
            throw StickError.disk("Could not prepare the password prompt: \(String(cString: strerror(errno))).")
        }
        defer { close(pair[0]) }

        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/libexec/authopen")
        p.arguments = ["-stdoutpipe", "-o", String(O_RDWR), raw]
        p.standardOutput = FileHandle(fileDescriptor: pair[1], closeOnDealloc: false)
        let err = Pipe()
        p.standardError = err
        do { try p.run() } catch {
            close(pair[1])
            throw StickError.disk("Could not start authopen: \(error.localizedDescription)")
        }
        close(pair[1])

        let fd = receiveDescriptor(on: pair[0])
        p.waitUntilExit()
        let message = String(decoding: err.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
            .trimmingCharacters(in: .whitespacesAndNewlines)
        if let fd { return fd }

        if p.terminationStatus == 0 && message.isEmpty || message.contains("-60006") || message.lowercased().contains("cancel") {
            throw StickError.disk("The password prompt was cancelled. Nothing was written.")
        }
        if message.contains("Operation not permitted") {
            throw StickError.disk("macOS blocked opening \(raw) (Operation not permitted). Nothing was written. Give this app Full Disk Access in System Settings › Privacy & Security › Full Disk Access (for stickflash-cli, the terminal app that runs it), then try again.")
        }
        throw StickError.disk("macOS did not open \(raw) for writing\(message.isEmpty ? "" : ": \(message)"). Nothing was written.")
    }

    /// Reads one SCM_RIGHTS message and returns the descriptor in it, or nil if none arrived.
    static func receiveDescriptor(on socket: Int32) -> Int32? {
        // On Darwin cmsghdr is 12 bytes (len, level, type), 4-byte aligned; the descriptor follows it.
        let headerSize = MemoryLayout<cmsghdr>.size
        let controlSize = headerSize + MemoryLayout<Int32>.size
        var dataByte = [UInt8](repeating: 0, count: 64)
        var control = [UInt8](repeating: 0, count: 64)
        let received: Int = dataByte.withUnsafeMutableBytes { dataBuf in
            control.withUnsafeMutableBytes { controlBuf in
                var iov = iovec(iov_base: dataBuf.baseAddress, iov_len: dataBuf.count)
                return withUnsafeMutablePointer(to: &iov) { iovPtr in
                    var msg = msghdr(msg_name: nil, msg_namelen: 0, msg_iov: iovPtr, msg_iovlen: 1,
                                     msg_control: controlBuf.baseAddress, msg_controllen: socklen_t(controlBuf.count), msg_flags: 0)
                    var n: Int
                    repeat { n = recvmsg(socket, &msg, 0) } while n < 0 && errno == EINTR
                    return n < 0 ? -1 : Int(msg.msg_controllen)
                }
            }
        }
        guard received >= controlSize else { return nil }
        return control.withUnsafeBytes { buf -> Int32? in
            let header = buf.load(as: cmsghdr.self)
            guard header.cmsg_level == SOL_SOCKET, header.cmsg_type == SCM_RIGHTS,
                  Int(header.cmsg_len) >= controlSize else { return nil }
            let fd = buf.loadUnaligned(fromByteOffset: headerSize, as: Int32.self)
            return fd >= 0 ? fd : nil
        }
    }
}
