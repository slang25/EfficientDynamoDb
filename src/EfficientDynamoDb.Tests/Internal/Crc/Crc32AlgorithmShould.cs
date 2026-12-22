using System;
using System.Text;
using EfficientDynamoDb.Internal.Crc;
using NUnit.Framework;
using Shouldly;

namespace EfficientDynamoDb.Tests.Internal.Crc;

[TestFixture]
public class Crc32AlgorithmShould
{
    [Test]
    public void MatchStandardIeeeTestVector()
    {
        var input = Encoding.ASCII.GetBytes("123456789");
        Crc32Algorithm.Compute(input).ShouldBe(0xCBF43926u);
    }

    [Test]
    public void MatchReferenceTableImplementationAcrossLengthsAndOffsets()
    {
        var proxy = new SafeProxy();
        var rng = new Random(12345);
        var buffer = new byte[100_000];
        rng.NextBytes(buffer);

        int[] lengths = [0, 1, 2, 3, 7, 15, 16, 17, 31, 32, 47, 48, 63, 64, 65, 79, 80, 95, 127, 128, 129, 255, 256, 513, 1024, 4097, 32772, 65536, 99980];
        int[] offsets = [0, 1, 3, 7, 15, 16];

        foreach (var offset in offsets)
        {
            foreach (var length in lengths)
            {
                var actual = Crc32Algorithm.Append(0, buffer, offset, length);
                var expected = proxy.AppendTable(0, buffer, offset, length);
                actual.ShouldBe(expected, $"Mismatch at offset={offset}, length={length}");

                // Also test non-zero initial CRC
                const uint seed = 0x1234ABCDu;
                var actualSeeded = Crc32Algorithm.Append(seed, buffer, offset, length);
                var expectedSeeded = proxy.AppendTable(seed, buffer, offset, length);
                actualSeeded.ShouldBe(expectedSeeded, $"Seeded mismatch at offset={offset}, length={length}");
            }
        }
    }

    [Test]
    public void MatchSingleShotWhenAppendedInChunks()
    {
        var rng = new Random(99);
        var buffer = new byte[40_000];
        rng.NextBytes(buffer);

        var expected = Crc32Algorithm.Compute(buffer);

        uint chunked = 0;
        var pos = 0;
        int[] chunkSizes = [1, 13, 64, 65, 127, 512, 4096, 16384, 73, 1000];
        var idx = 0;
        while (pos < buffer.Length)
        {
            var len = Math.Min(chunkSizes[idx++ % chunkSizes.Length], buffer.Length - pos);
            chunked = Crc32Algorithm.Append(chunked, buffer, pos, len);
            pos += len;
        }

        chunked.ShouldBe(expected);
    }
}
