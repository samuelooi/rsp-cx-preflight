using System;
using System.Globalization;

namespace CxPreflight.Core
{
    /// <summary>
    /// The 22-character IFC GUID, written as the Revit IFC exporter writes it (GUIDUtil.ConvertToIFCGuid):
    /// the GUID's 16 bytes in their printed order, the first byte as 2 characters and each following
    /// 3 bytes as 4, in IFC's base-64 alphabet.
    /// </summary>
    public static class IfcGuid
    {
        private const string Chars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";

        public static string Compress(Guid g)
        {
            string hex = g.ToString("N");
            var b = new byte[16];
            for (int i = 0; i < 16; i++) b[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

            var buf = new char[22];
            Write(buf, 0, 2, b[0]);
            for (int k = 0; k < 5; k++)
            {
                int at = 1 + 3 * k;
                Write(buf, 2 + 4 * k, 4, ((ulong)b[at] << 16) | ((ulong)b[at + 1] << 8) | b[at + 2]);
            }
            return new string(buf);
        }

        public static Guid Expand(string ifc)
        {
            if (ifc == null || ifc.Length != 22) throw new FormatException("An IFC GUID has 22 characters.");
            var b = new byte[16];
            b[0] = (byte)Read(ifc, 0, 2);
            for (int k = 0; k < 5; k++)
            {
                ulong n = Read(ifc, 2 + 4 * k, 4);
                int at = 1 + 3 * k;
                b[at] = (byte)(n >> 16);
                b[at + 1] = (byte)(n >> 8);
                b[at + 2] = (byte)n;
            }
            var hex = new System.Text.StringBuilder(32);
            foreach (byte x in b) hex.Append(x.ToString("x2", CultureInfo.InvariantCulture));
            return Guid.ParseExact(hex.ToString(), "N");
        }

        private static void Write(char[] buf, int offset, int len, ulong n)
        {
            for (int j = 0; j < len; j++)
            {
                buf[offset + len - j - 1] = Chars[(int)(n % 64)];
                n /= 64;
            }
        }

        private static ulong Read(string s, int offset, int len)
        {
            ulong n = 0;
            for (int j = 0; j < len; j++)
            {
                int v = Chars.IndexOf(s[offset + j]);
                if (v < 0) throw new FormatException("Not an IFC GUID character: " + s[offset + j]);
                n = n * 64 + (ulong)v;
            }
            return n;
        }
    }
}
