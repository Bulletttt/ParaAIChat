// QrEncoder.cs —— 本机生成二维码（不联网、不依赖第三方 DLL）
// QR Code Model 2 / byte mode / 纠错等级 L / 版本 1~10，自动挑最优掩码。
// 算法按 Project Nayuki 的公开实现移植（MIT License）：
//   https://www.nayuki.io/page/qr-code-generator-library
// 只吃登录用的那条 URL（约 70 字节，落在 v4），不会用来编码任何密钥。

using System;
using System.Collections.Generic;
using System.Text;

namespace ParaAIChat
{
    internal static class QrEncoder
    {
        // 版本 1..10，纠错等级 L 的每块纠错码字数 / 块数
        private static readonly int[] EccPerBlock = { -1, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18 };
        private static readonly int[] NumBlocks   = { -1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 4 };
        private const int FormatBitsL = 1;   // EC level L 在格式信息里的值

        public static bool[,] Encode(string text)
        {
            byte[] payload = Encoding.UTF8.GetBytes(text == null ? "" : text);
            int ver = 0;
            for (int v = 1; v <= 10; v++)
            {
                long need = 4L + (v <= 9 ? 8L : 16L) + 8L * payload.Length;
                if (need <= (long)DataCodewords(v) * 8L) { ver = v; break; }
            }
            if (ver == 0) throw new ArgumentException("二维码内容太长");
            return new Qr(ver, MakeDataCodewords(payload, ver)).Modules();
        }

        // ---------- 容量与比特流 ----------
        private static int RawModules(int ver)
        {
            int size = ver * 4 + 17;
            int r = size * size;
            r -= 8 * 8 * 3;                 // 三个定位图形 + 分隔符
            r -= 15 * 2 + 1;                // 格式信息 + 固定黑点
            r -= (size - 16) * 2;           // 定时图形
            if (ver >= 2)
            {
                int numAlign = ver / 7 + 2;
                r -= (numAlign - 1) * (numAlign - 1) * 25;
                r -= (numAlign - 2) * 2 * 20;
                if (ver >= 7) r -= 6 * 3 * 2;
            }
            return r;
        }

        private static int DataCodewords(int ver)
        {
            return RawModules(ver) / 8 - EccPerBlock[ver] * NumBlocks[ver];
        }

        private static byte[] MakeDataCodewords(byte[] payload, int ver)
        {
            int cap = DataCodewords(ver) * 8;
            List<int> bits = new List<int>(cap);
            AppendBits(bits, 4, 4);                                  // byte mode
            AppendBits(bits, payload.Length, ver <= 9 ? 8 : 16);      // 字符数
            for (int i = 0; i < payload.Length; i++) AppendBits(bits, payload[i], 8);
            AppendBits(bits, 0, Math.Min(4, cap - bits.Count));       // 结束符
            AppendBits(bits, 0, (8 - bits.Count % 8) % 8);             // 补齐到字节
            for (int pad = 0xEC; bits.Count < cap; pad ^= 0xEC ^ 0x11)
                AppendBits(bits, pad, 8);

            byte[] result = new byte[bits.Count / 8];
            for (int i = 0; i < bits.Count; i++)
                if (bits[i] != 0) result[i >> 3] |= (byte)(1 << (7 - (i & 7)));
            return result;
        }

        private static void AppendBits(List<int> bits, int val, int len)
        {
            for (int i = len - 1; i >= 0; i--) bits.Add((val >> i) & 1);
        }

        // ---------- Reed-Solomon ----------
        private static int RsMul(int x, int y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return z & 0xFF;
        }

        private static byte[] RsDivisor(int degree)
        {
            byte[] r = new byte[degree];
            r[degree - 1] = 1;
            int root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < r.Length; j++)
                {
                    r[j] = (byte)RsMul(r[j] & 0xFF, root);
                    if (j + 1 < r.Length) r[j] ^= r[j + 1];
                }
                root = RsMul(root, 0x02);
            }
            return r;
        }

        private static byte[] RsRemainder(byte[] data, byte[] divisor)
        {
            byte[] r = new byte[divisor.Length];
            for (int k = 0; k < data.Length; k++)
            {
                int factor = (data[k] ^ r[0]) & 0xFF;
                Array.Copy(r, 1, r, 0, r.Length - 1);
                r[r.Length - 1] = 0;
                for (int i = 0; i < r.Length; i++)
                    r[i] ^= (byte)RsMul(divisor[i] & 0xFF, factor);
            }
            return r;
        }

        // ---------- 矩阵 ----------
        private sealed class Qr
        {
            private readonly int ver, size;
            private readonly bool[,] mod;
            private bool[,] fn;

            internal Qr(int ver, byte[] data)
            {
                this.ver = ver;
                size = ver * 4 + 17;
                mod = new bool[size, size];
                fn = new bool[size, size];

                DrawFunctionPatterns();
                DrawCodewords(AddEccAndInterleave(data));

                int best = 0, min = int.MaxValue;
                for (int m = 0; m < 8; m++)
                {
                    ApplyMask(m);
                    DrawFormatBits(m);
                    int p = Penalty();
                    if (p < min) { min = p; best = m; }
                    ApplyMask(m);   // XOR 两次等于撤销
                }
                ApplyMask(best);
                DrawFormatBits(best);
                fn = null;
            }

            internal bool[,] Modules() { return mod; }

            private void SetFn(int x, int y, bool dark) { mod[y, x] = dark; fn[y, x] = true; }
            private static bool Bit(int v, int i) { return ((v >> i) & 1) != 0; }

            private int[] AlignPos()
            {
                if (ver == 1) return new int[0];
                int n = ver / 7 + 2;
                int step = (ver * 8 + n * 3 + 5) / (n * 4 - 4) * 2;
                int[] r = new int[n];
                r[0] = 6;
                for (int i = r.Length - 1, pos = size - 7; i >= 1; i--, pos -= step) r[i] = pos;
                return r;
            }

            private void DrawFunctionPatterns()
            {
                for (int i = 0; i < size; i++)
                {
                    SetFn(6, i, i % 2 == 0);
                    SetFn(i, 6, i % 2 == 0);
                }
                DrawFinder(3, 3);
                DrawFinder(size - 4, 3);
                DrawFinder(3, size - 4);

                int[] ap = AlignPos();
                int n = ap.Length;
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                        if (!(i == 0 && j == 0 || i == 0 && j == n - 1 || i == n - 1 && j == 0))
                            DrawAlign(ap[i], ap[j]);

                DrawFormatBits(0);   // 占位，后面按最终掩码覆盖
                DrawVersion();
            }

            private void DrawFinder(int x, int y)
            {
                for (int dy = -4; dy <= 4; dy++)
                    for (int dx = -4; dx <= 4; dx++)
                    {
                        int xx = x + dx, yy = y + dy;
                        if (xx < 0 || xx >= size || yy < 0 || yy >= size) continue;
                        int d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                        SetFn(xx, yy, d != 2 && d != 4);
                    }
            }

            private void DrawAlign(int x, int y)
            {
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                        SetFn(x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }

            private void DrawFormatBits(int mask)
            {
                int data = (FormatBitsL << 3) | mask;
                int rem = data;
                for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
                int bits = ((data << 10) | rem) ^ 0x5412;

                for (int i = 0; i <= 5; i++) SetFn(8, i, Bit(bits, i));
                SetFn(8, 7, Bit(bits, 6));
                SetFn(8, 8, Bit(bits, 7));
                SetFn(7, 8, Bit(bits, 8));
                for (int i = 9; i < 15; i++) SetFn(14 - i, 8, Bit(bits, i));

                for (int i = 0; i < 8; i++) SetFn(size - 1 - i, 8, Bit(bits, i));
                for (int i = 8; i < 15; i++) SetFn(8, size - 15 + i, Bit(bits, i));
                SetFn(8, size - 8, true);
            }

            private void DrawVersion()
            {
                if (ver < 7) return;
                int rem = ver;
                for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
                int bits = (ver << 12) | rem;
                for (int i = 0; i < 18; i++)
                {
                    bool b = Bit(bits, i);
                    int a = size - 11 + i % 3, c = i / 3;
                    SetFn(a, c, b);
                    SetFn(c, a, b);
                }
            }

            private byte[] AddEccAndInterleave(byte[] data)
            {
                int blocks = NumBlocks[ver], eccLen = EccPerBlock[ver];
                int raw = RawModules(ver) / 8;
                int shortBlocks = blocks - raw % blocks;
                int shortLen = raw / blocks;

                byte[][] bl = new byte[blocks][];
                byte[] div = RsDivisor(eccLen);
                for (int i = 0, k = 0; i < blocks; i++)
                {
                    int datLen = shortLen - eccLen + (i < shortBlocks ? 0 : 1);
                    byte[] dat = new byte[datLen];
                    Array.Copy(data, k, dat, 0, datLen);
                    k += datLen;
                    byte[] ecc = RsRemainder(dat, div);
                    byte[] b = new byte[shortLen + 1];
                    Array.Copy(dat, 0, b, 0, dat.Length);
                    Array.Copy(ecc, 0, b, b.Length - eccLen, ecc.Length);
                    bl[i] = b;
                }

                byte[] result = new byte[raw];
                for (int i = 0, k = 0; i < bl[0].Length; i++)
                    for (int j = 0; j < bl.Length; j++)
                        if (i != shortLen - eccLen || j >= shortBlocks)
                            result[k++] = bl[j][i];
                return result;
            }

            private void DrawCodewords(byte[] data)
            {
                int i = 0;
                for (int right = size - 1; right >= 1; right -= 2)
                {
                    if (right == 6) right = 5;
                    for (int vert = 0; vert < size; vert++)
                        for (int j = 0; j < 2; j++)
                        {
                            int x = right - j;
                            bool up = ((right + 1) & 2) == 0;
                            int y = up ? size - 1 - vert : vert;
                            if (!fn[y, x] && i < data.Length * 8)
                            {
                                mod[y, x] = Bit(data[i >> 3], 7 - (i & 7));
                                i++;
                            }
                        }
                }
            }

            private void ApplyMask(int m)
            {
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        bool inv;
                        switch (m)
                        {
                            case 0: inv = (x + y) % 2 == 0; break;
                            case 1: inv = y % 2 == 0; break;
                            case 2: inv = x % 3 == 0; break;
                            case 3: inv = (x + y) % 3 == 0; break;
                            case 4: inv = (x / 3 + y / 2) % 2 == 0; break;
                            case 5: inv = x * y % 2 + x * y % 3 == 0; break;
                            case 6: inv = (x * y % 2 + x * y % 3) % 2 == 0; break;
                            default: inv = ((x + y) % 2 + x * y % 3) % 2 == 0; break;
                        }
                        if (inv && !fn[y, x]) mod[y, x] = !mod[y, x];
                    }
            }

            private int Penalty()
            {
                int result = 0;
                for (int y = 0; y < size; y++)
                {
                    bool col = false; int run = 0; int[] h = new int[7];
                    for (int x = 0; x < size; x++)
                    {
                        if (mod[y, x] == col)
                        {
                            run++;
                            if (run == 5) result += 3;
                            else if (run > 5) result++;
                        }
                        else
                        {
                            AddHistory(run, h);
                            if (!col) result += FinderCount(h) * 40;
                            col = mod[y, x]; run = 1;
                        }
                    }
                    result += Terminate(col, run, h) * 40;
                }
                for (int x = 0; x < size; x++)
                {
                    bool col = false; int run = 0; int[] h = new int[7];
                    for (int y = 0; y < size; y++)
                    {
                        if (mod[y, x] == col)
                        {
                            run++;
                            if (run == 5) result += 3;
                            else if (run > 5) result++;
                        }
                        else
                        {
                            AddHistory(run, h);
                            if (!col) result += FinderCount(h) * 40;
                            col = mod[y, x]; run = 1;
                        }
                    }
                    result += Terminate(col, run, h) * 40;
                }
                for (int y = 0; y < size - 1; y++)
                    for (int x = 0; x < size - 1; x++)
                    {
                        bool c = mod[y, x];
                        if (c == mod[y, x + 1] && c == mod[y + 1, x] && c == mod[y + 1, x + 1])
                            result += 3;
                    }
                int dark = 0;
                for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) if (mod[y, x]) dark++;
                int total = size * size;
                int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
                result += k * 10;
                return result;
            }

            private void AddHistory(int len, int[] h)
            {
                if (h[0] == 0) len += size;
                Array.Copy(h, 0, h, 1, h.Length - 1);
                h[0] = len;
            }

            private static int FinderCount(int[] h)
            {
                int n = h[1];
                bool core = n > 0 && h[2] == n && h[3] == n * 3 && h[4] == n && h[5] == n;
                return (core && h[0] >= n * 4 && h[6] >= n ? 1 : 0)
                     + (core && h[6] >= n * 4 && h[0] >= n ? 1 : 0);
            }

            private int Terminate(bool col, int len, int[] h)
            {
                if (col) { AddHistory(len, h); len = 0; }
                len += size;
                AddHistory(len, h);
                return FinderCount(h);
            }
        }
    }
}
