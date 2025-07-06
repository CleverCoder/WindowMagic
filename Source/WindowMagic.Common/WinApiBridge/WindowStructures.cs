using System;
using System.Runtime.InteropServices;

namespace WindowMagic.Common.WinApiBridge
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;

        public RECT(int left, int top, int right, int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public override bool Equals(object obj)
        {
            if (!(obj is RECT))
                return false;

            var rect = (RECT)obj;
            return Left == rect.Left &&
                   Top == rect.Top &&
                   Right == rect.Right &&
                   Bottom == rect.Bottom;
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Left, Top, Right, Bottom);
        }

        public override string ToString()
        {
            return $"{{Left={Left},Top={Top},Right={Right},Bottom={Bottom}}}";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;

        public POINT(int x, int y)
        {
            X = x;
            Y = y;
        }

        public override string ToString()
        {
            return $"{{X={X},Y={Y}}}";
        }
    }
}
