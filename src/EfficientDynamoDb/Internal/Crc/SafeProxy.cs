using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace EfficientDynamoDb.Internal.Crc
{
	internal class SafeProxy
	{
		private const uint Poly = 0xedb88320u;

		private readonly uint[] _table = new uint[16 * 256];

		internal SafeProxy()
		{
			Init(Poly);
		}

		protected void Init(uint poly)
		{
			var table = _table;
			for (uint i = 0; i < 256; i++)
			{
				uint res = i;
				for (int t = 0; t < 16; t++)
				{
					for (int k = 0; k < 8; k++) res = (res & 1) == 1 ? poly ^ (res >> 1) : (res >> 1);
					table[(t * 256) + i] = res;
				}
			}
		}

		public unsafe uint Append(uint crc, byte[] input, int offset, int length)
		{
			if (length == 0)
				return crc;

			fixed (byte* pBase = input)
			{
				var ptr = pBase + offset;

				if (Pclmulqdq.IsSupported && Sse41.IsSupported && length >= 64)
					return AppendPclmulqdq(crc, ptr, length);

				if (Crc32.IsSupported)
					return AppendArm(crc, ptr, length);

				return AppendTable(crc, ptr, length);
			}
		}

		private unsafe uint AppendPclmulqdq(uint crc, byte* ptr, int length)
		{
			uint crcLocal = ~crc;

			var x0 = Sse2.LoadVector128(ptr).AsUInt64();
			var x1 = Sse2.LoadVector128(ptr + 16).AsUInt64();
			var x2 = Sse2.LoadVector128(ptr + 32).AsUInt64();
			var x3 = Sse2.LoadVector128(ptr + 48).AsUInt64();
			ptr += 64;
			length -= 64;

			x0 = Sse2.Xor(x0, Vector128.CreateScalar(crcLocal).AsUInt64());

			if (length >= 64)
			{
				var k1k2 = Vector128.Create(0x154442bd4UL, 0x1c6e41596UL);
				do
				{
					x0 = Fold(x0, Sse2.LoadVector128(ptr).AsUInt64(), k1k2);
					x1 = Fold(x1, Sse2.LoadVector128(ptr + 16).AsUInt64(), k1k2);
					x2 = Fold(x2, Sse2.LoadVector128(ptr + 32).AsUInt64(), k1k2);
					x3 = Fold(x3, Sse2.LoadVector128(ptr + 48).AsUInt64(), k1k2);
					ptr += 64;
					length -= 64;
				} while (length >= 64);
			}

			var k3k4 = Vector128.Create(0x1751997d0UL, 0x0ccaa009eUL);
			x1 = Fold(x0, x1, k3k4);
			x2 = Fold(x1, x2, k3k4);
			x3 = Fold(x2, x3, k3k4);

			while (length >= 16)
			{
				x3 = Fold(x3, Sse2.LoadVector128(ptr).AsUInt64(), k3k4);
				ptr += 16;
				length -= 16;
			}

			// Fold 128 bits -> 64 bits
			var t = Pclmulqdq.CarrylessMultiply(x3, k3k4, 0x10);
			x3 = Sse2.Xor(Sse2.ShiftRightLogical128BitLane(x3, 8), t);

			// Fold 64 bits -> 32 bits
			var mask32 = Vector128.Create(0xFFFFFFFFUL, 0UL);
			var k5 = Vector128.Create(0x163cd6124UL, 0UL);
			t = Pclmulqdq.CarrylessMultiply(Sse2.And(x3, mask32), k5, 0x00);
			x3 = Sse2.Xor(Sse2.ShiftRightLogical128BitLane(x3, 4), t);

			// Barrett reduction 64 bits -> 32 bits
			var up = Vector128.Create(0x1f7011641UL, 0x1db710641UL);
			t = Pclmulqdq.CarrylessMultiply(Sse2.And(x3, mask32), up, 0x00);
			t = Pclmulqdq.CarrylessMultiply(Sse2.And(t, mask32), up, 0x10);
			x3 = Sse2.Xor(x3, t);

			crcLocal = Sse41.Extract(x3.AsUInt32(), 1);

			if (length > 0)
			{
				fixed (uint* table = _table)
				{
					while (--length >= 0)
						crcLocal = table[(byte)(crcLocal ^ *ptr++)] ^ (crcLocal >> 8);
				}
			}

			return ~crcLocal;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static Vector128<ulong> Fold(Vector128<ulong> x, Vector128<ulong> data, Vector128<ulong> k)
		{
			var lo = Pclmulqdq.CarrylessMultiply(x, k, 0x00);
			var hi = Pclmulqdq.CarrylessMultiply(x, k, 0x11);
			return Sse2.Xor(Sse2.Xor(lo, hi), data);
		}

		private static unsafe uint AppendArm(uint crc, byte* ptr, int length)
		{
			uint crcLocal = ~crc;

			if (Crc32.Arm64.IsSupported)
			{
				while (length >= 8)
				{
					crcLocal = Crc32.Arm64.ComputeCrc32(crcLocal, Unsafe.ReadUnaligned<ulong>(ptr));
					ptr += 8;
					length -= 8;
				}
			}

			while (length >= 4)
			{
				crcLocal = Crc32.ComputeCrc32(crcLocal, Unsafe.ReadUnaligned<uint>(ptr));
				ptr += 4;
				length -= 4;
			}

			while (length > 0)
			{
				crcLocal = Crc32.ComputeCrc32(crcLocal, *ptr++);
				length--;
			}

			return ~crcLocal;
		}

		internal unsafe uint AppendTable(uint crc, byte[] input, int offset, int length)
		{
			if (length == 0)
				return crc;

			fixed (byte* pBase = input)
				return AppendTable(crc, pBase + offset, length);
		}

		internal unsafe uint AppendTable(uint crc, byte* ptr, int length)
		{
			uint crcLocal = ~crc;

			fixed (uint* table = _table)
			{
				while (length >= 16)
				{
					var a = table[(3 * 256) + ptr[12]]
						^ table[(2 * 256) + ptr[13]]
						^ table[(1 * 256) + ptr[14]]
						^ table[(0 * 256) + ptr[15]];

					var b = table[(7 * 256) + ptr[8]]
						^ table[(6 * 256) + ptr[9]]
						^ table[(5 * 256) + ptr[10]]
						^ table[(4 * 256) + ptr[11]];

					var c = table[(11 * 256) + ptr[4]]
						^ table[(10 * 256) + ptr[5]]
						^ table[(9 * 256) + ptr[6]]
						^ table[(8 * 256) + ptr[7]];

					var d = table[(15 * 256) + ((byte)crcLocal ^ ptr[0])]
						^ table[(14 * 256) + ((byte)(crcLocal >> 8) ^ ptr[1])]
						^ table[(13 * 256) + ((byte)(crcLocal >> 16) ^ ptr[2])]
						^ table[(12 * 256) + ((crcLocal >> 24) ^ ptr[3])];

					crcLocal = d ^ c ^ b ^ a;
					ptr += 16;
					length -= 16;
				}

				while (--length >= 0)
					crcLocal = table[(byte)(crcLocal ^ *ptr++)] ^ (crcLocal >> 8);
			}

			return ~crcLocal;
		}
	}
}
