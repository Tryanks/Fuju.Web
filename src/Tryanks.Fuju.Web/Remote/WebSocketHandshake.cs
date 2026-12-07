namespace Tryanks.Fuju.Web.Remote;

/// <summary>The server's side of the WebSocket opening handshake (RFC 6455, section 4.2.2).</summary>
internal static class WebSocketHandshake
{
    private const string Guid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    /// <summary>The <c>Sec-WebSocket-Accept</c> value for a client's <c>Sec-WebSocket-Key</c>.</summary>
    public static string Accept(string key)
    {
        string text = key.Trim() + Guid;
        var bytes = new byte[text.Length];
        for (int i = 0; i < text.Length; i++)
            bytes[i] = text[i] < 128 ? (byte)text[i] : (byte)'?';
        return Convert.ToBase64String(Sha1(bytes));
    }

    // SHA-1 of a short input, as the handshake needs it; written here so that the server does not link a hash library.
    internal static byte[] Sha1(ReadOnlySpan<byte> data)
    {
        uint h0 = 0x67452301, h1 = 0xEFCDAB89, h2 = 0x98BADCFE, h3 = 0x10325476, h4 = 0xC3D2E1F0;
        int padded = ((data.Length + 8) / 64 + 1) * 64;
        var message = new byte[padded];
        data.CopyTo(message);
        message[data.Length] = 0x80;
        ulong bits = (ulong)data.Length * 8;
        for (int i = 0; i < 8; i++)
            message[padded - 1 - i] = (byte)(bits >> (8 * i));
        Span<uint> w = stackalloc uint[80];
        for (int chunk = 0; chunk < padded; chunk += 64)
        {
            for (int i = 0; i < 16; i++)
            {
                int at = chunk + 4 * i;
                w[i] = (uint)(message[at] << 24 | message[at + 1] << 16 | message[at + 2] << 8 | message[at + 3]);
            }

            for (int i = 16; i < 80; i++)
                w[i] = uint.RotateLeft(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1);
            uint a = h0, b = h1, c = h2, d = h3, e = h4;
            for (int i = 0; i < 80; i++)
            {
                (uint f, uint k) = i switch
                {
                    < 20 => ((b & c) | (~b & d), 0x5A827999u),
                    < 40 => (b ^ c ^ d, 0x6ED9EBA1u),
                    < 60 => ((b & c) | (b & d) | (c & d), 0x8F1BBCDCu),
                    _ => (b ^ c ^ d, 0xCA62C1D6u),
                };
                uint t = uint.RotateLeft(a, 5) + f + e + k + w[i];
                e = d;
                d = c;
                c = uint.RotateLeft(b, 30);
                b = a;
                a = t;
            }

            h0 += a;
            h1 += b;
            h2 += c;
            h3 += d;
            h4 += e;
        }

        var hash = new byte[20];
        uint[] parts = [h0, h1, h2, h3, h4];
        for (int i = 0; i < 5; i++)
        {
            hash[4 * i] = (byte)(parts[i] >> 24);
            hash[4 * i + 1] = (byte)(parts[i] >> 16);
            hash[4 * i + 2] = (byte)(parts[i] >> 8);
            hash[4 * i + 3] = (byte)parts[i];
        }

        return hash;
    }
}
