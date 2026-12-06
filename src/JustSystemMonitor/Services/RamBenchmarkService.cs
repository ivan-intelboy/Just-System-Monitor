using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Services;

/// <summary>
/// High-precision pointer-chasing microbenchmark measuring L1/L2/L3 cache and DRAM latency in nanoseconds,
/// alongside sequential memory bandwidth.
/// </summary>
public sealed class RamBenchmarkService
{
    public Task<RamLatencyResult> RunBenchmarkAsync(CancellationToken ct = default)
    {
        return Task.Run(() => RunBenchmarkInternal(ct), ct);
    }

    private static RamLatencyResult RunBenchmarkInternal(CancellationToken ct)
    {
        var previousPriority = Thread.CurrentThread.Priority;
        Thread.CurrentThread.Priority = ThreadPriority.Highest;
        try
        {
            // Sizes tailored for desktop CPUs (L1 ~32-48KB, L2 ~256KB-1.25MB, L3 fits inside STLB/L3, DRAM >= 128MB)
            double l1 = MeasureLatencyNs(16 * 1024, iterations: 6_000_000, ct);
            double l2 = MeasureLatencyNs(256 * 1024, iterations: 4_000_000, ct);
            double l3 = MeasureLatencyNs(3 * 1024 * 1024, iterations: 2_000_000, ct);
            double dram = MeasureLatencyNs(128 * 1024 * 1024, iterations: 1_500_000, ct);
            var (readGb, writeGb) = MeasureBandwidthGBs(64 * 1024 * 1024, ct);

            return new RamLatencyResult
            {
                TimestampUtc = DateTime.UtcNow,
                L1LatencyNs = Math.Round(l1, 2),
                L2LatencyNs = Math.Round(l2, 2),
                L3LatencyNs = Math.Round(l3, 2),
                DramLatencyNs = Math.Round(dram, 2),
                ReadBandwidthGBs = Math.Round(readGb, 2),
                WriteBandwidthGBs = Math.Round(writeGb, 2)
            };
        }
        finally
        {
            Thread.CurrentThread.Priority = previousPriority;
        }
    }

    private static unsafe double MeasureLatencyNs(int bufferBytes, int iterations, CancellationToken ct)
    {
        const int stride = 64; // Cache line size (64 bytes)
        int nodeCount = bufferBytes / stride;
        nuint memSize = (nuint)(nodeCount * stride);
        byte* raw = (byte*)NativeMemory.AlignedAlloc(memSize, 64);

        try
        {
            // Build a single random Hamiltonian cycle using Sattolo's algorithm on 64-byte strides
            int[] perm = new int[nodeCount];
            for (int i = 0; i < nodeCount; i++) perm[i] = i;

            var rng = new Random(1337 + nodeCount);
            for (int i = nodeCount - 1; i > 0; i--)
            {
                int j = rng.Next(i); // strictly < i ensures a single cycle covering all nodes
                (perm[i], perm[j]) = (perm[j], perm[i]);
            }

            // Store byte offsets inside each 64-byte cache line
            for (int i = 0; i < nodeCount; i++)
            {
                int nextIndex = perm[i];
                *(long*)(raw + (long)i * stride) = (long)nextIndex * stride;
            }

            ct.ThrowIfCancellationRequested();

            // Warm-up pass to fault in pages and populate TLB
            long offset = 0;
            int warmSteps = Math.Min(nodeCount * 2, 200_000);
            for (int i = 0; i < warmSteps; i++)
            {
                offset = *(long*)(raw + offset);
            }

            // Timed unrolled pointer-chasing loop (8 dependent loads per iteration)
            int unrolledIters = iterations / 8;
            long startTicks = Stopwatch.GetTimestamp();

            for (int i = 0; i < unrolledIters; i++)
            {
                offset = *(long*)(raw + offset);
                offset = *(long*)(raw + offset);
                offset = *(long*)(raw + offset);
                offset = *(long*)(raw + offset);
                offset = *(long*)(raw + offset);
                offset = *(long*)(raw + offset);
                offset = *(long*)(raw + offset);
                offset = *(long*)(raw + offset);
            }

            long elapsedTicks = Stopwatch.GetTimestamp() - startTicks;
            // Prevent dead-code elimination
            if (offset == long.MinValue) Console.Write(offset);

            double elapsedNs = elapsedTicks * (1_000_000_000.0 / Stopwatch.Frequency);
            double totalAccesses = unrolledIters * 8.0;
            return elapsedNs / totalAccesses;
        }
        finally
        {
            NativeMemory.AlignedFree(raw);
        }
    }

    private static unsafe (double ReadGBs, double WriteGBs) MeasureBandwidthGBs(int bufferBytes, CancellationToken ct)
    {
        int count = bufferBytes / sizeof(ulong);
        nuint bytes = (nuint)(count * sizeof(ulong));
        ulong* buf = (ulong*)NativeMemory.AlignedAlloc(bytes, 64);

        try
        {
            // Sequential write pass
            for (int i = 0; i < count; i++) buf[i] = (ulong)i;

            ct.ThrowIfCancellationRequested();
            long wStart = Stopwatch.GetTimestamp();
            const int passes = 4;
            for (int p = 0; p < passes; p++)
            {
                ulong val = (ulong)(p + 1);
                for (int i = 0; i < count; i += 8)
                {
                    buf[i] = val;
                    buf[i + 1] = val;
                    buf[i + 2] = val;
                    buf[i + 3] = val;
                    buf[i + 4] = val;
                    buf[i + 5] = val;
                    buf[i + 6] = val;
                    buf[i + 7] = val;
                }
            }
            double writeSec = (Stopwatch.GetTimestamp() - wStart) / (double)Stopwatch.Frequency;
            double writeGBs = (bytes * (double)passes) / (writeSec * 1_000_000_000.0);

            ct.ThrowIfCancellationRequested();
            long rStart = Stopwatch.GetTimestamp();
            ulong sum0 = 0, sum1 = 0, sum2 = 0, sum3 = 0;
            for (int p = 0; p < passes; p++)
            {
                for (int i = 0; i < count; i += 4)
                {
                    sum0 += buf[i];
                    sum1 += buf[i + 1];
                    sum2 += buf[i + 2];
                    sum3 += buf[i + 3];
                }
            }
            double readSec = (Stopwatch.GetTimestamp() - rStart) / (double)Stopwatch.Frequency;
            if ((sum0 + sum1 + sum2 + sum3) == ulong.MaxValue) Console.Write(sum0);
            double readGBs = (bytes * (double)passes) / (readSec * 1_000_000_000.0);

            return (readGBs, writeGBs);
        }
        finally
        {
            NativeMemory.AlignedFree(buf);
        }
    }
}
