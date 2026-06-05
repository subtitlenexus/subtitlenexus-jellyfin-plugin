using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.SubtitleNexus.Services;









public class NexusHasher
{
    private const int ChunkSize = 65536;

    private static (byte[] Head, byte[] Tail, long Size) ReadEndpoints(string path)
    {
        var fi = new FileInfo(path);
        long size = fi.Length;
        var head = new byte[(int)Math.Min(size, ChunkSize)];
        byte[] tail;

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize);
        ReadExact(fs, head, head.Length);

        if (size > ChunkSize)
        {
            tail = new byte[ChunkSize];
            fs.Seek(Math.Max(size - ChunkSize, 0), SeekOrigin.Begin);
            ReadExact(fs, tail, tail.Length);
        }
        else
        {
            tail = Array.Empty<byte>();
        }

        return (head, tail, size);
    }

    private static void ReadExact(Stream s, byte[] buf, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = s.Read(buf, read, count - read);
            if (n <= 0)
            {
                
                break;
            }

            read += n;
        }
    }

    
    
    
    
    
    
    public string OsHash(string path)
    {
        var (head, tail, size) = ReadEndpoints(path);
        ulong h = (ulong)size;

        foreach (var buf in new[] { head, tail })
        {
            int limit = buf.Length - (buf.Length % 8);
            for (int i = 0; i < limit; i += 8)
            {
                h += BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(i, 8));
            }
        }

        return h.ToString("x16", CultureInfo.InvariantCulture);
    }

    
    
    
    
    
    
    
    public string Sha256Endpoints(string path)
    {
        var (head, tail, size) = ReadEndpoints(path);

        using var sha = SHA256.Create();
        sha.TransformBlock(head, 0, head.Length, null, 0);
        if (tail.Length > 0)
        {
            sha.TransformBlock(tail, 0, tail.Length, null, 0);
        }

        var sizeBytes = Encoding.UTF8.GetBytes(size.ToString(CultureInfo.InvariantCulture));
        sha.TransformFinalBlock(sizeBytes, 0, sizeBytes.Length);

        var digest = sha.Hash!;
        var sb = new StringBuilder(digest.Length * 2);
        foreach (var b in digest)
        {
            sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }
}
