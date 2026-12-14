using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hil.Core;

// Same source is compiled against each pinned revision, on the same runner.
if (args.Length != 2 || args[0] is not ("throughput" or "trace"))
    throw new ArgumentException("Usage: Hil.ReviewProbe throughput|trace output.json");
object result;
if (args[0] == "throughput")
{
    const int steps = 30000;
    var runs = new List<object>();
    var speeds = new List<double>();
    var allocations = new List<double>();
    for (int trial = 0; trial < 3; trial++)
    {
        var bench = new Bench();
        bench.Run(10);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long before = GC.GetTotalAllocatedBytes(true);
        var clock = Stopwatch.StartNew();
        bench.Run(600);
        clock.Stop();
        long bytes = GC.GetTotalAllocatedBytes(true) - before;
        if (Math.Abs(bench.Time - 610) > 1e-8) throw new InvalidOperationException("Expected 30,000 measured steps.");
        double rate = steps / clock.Elapsed.TotalSeconds, perStep = bytes / (double)steps;
        speeds.Add(rate); allocations.Add(perStep);
        runs.Add(new { Steps = steps, Seconds = clock.Elapsed.TotalSeconds, StepsPerSecond = rate, BytesPerStep = perStep });
    }
    speeds.Sort(); allocations.Sort();
    result = new { MedianStepsPerSecond = speeds[1], MedianBytesPerStep = allocations[1], Trials = runs };
}
else
{
    var bench = new Bench();
    var registry = bench.Variables;
    var variables = registry.All.Where(v => v.Path.StartsWith("ECU/", StringComparison.Ordinal) ||
        v.Path.StartsWith("Vehicle/Input/", StringComparison.Ordinal)).OrderBy(v => v.Path, StringComparer.Ordinal).ToArray();
    if (variables.Length < 100) throw new InvalidOperationException("ECU reference revision does not contain the expected domains.");
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var v in variables) hash.AppendData(Encoding.UTF8.GetBytes(v.Path + "\n"));
    Span<byte> bits = stackalloc byte[8];
    for (int step = 0; step < 3000; step++)
    {
        switch (step)
        {
            case 250: registry.Write("Vehicle/Input/Accelerator", 85); break;
            case 500: registry.Write("Vehicle/Input/Brake", 80); registry.Write("Vehicle/Input/RoadFriction", .2); break;
            case 750: registry.Write("Vehicle/Input/SupplyVoltage", 7); break;
            case 1000: registry.Write("Vehicle/Input/SupplyVoltage", 17); break;
            case 1250: registry.Write("Vehicle/Input/SupplyVoltage", 13.5); registry.Write("Vehicle/Input/Brake", 0); break;
            case 1500: registry.Write("Vehicle/Input/ChargePlug", 1); registry.Write("Vehicle/Input/Ignition", 0); break;
            case 1750: registry.Write("Vehicle/Input/ChargePlug", 0); registry.Write("Vehicle/Input/Ignition", 1); break;
            case 2000: registry.Write("ECU/ABS/InjectFault", 1); registry.Write("Vehicle/Input/Steering", 120); break;
            case 2250: registry.Write("ECU/ABS/InjectFault", 0); registry.Write("Vehicle/Input/TyreLeak", 2); break;
            case 2500: registry.Write("Vehicle/Input/DoorOpen", 1); registry.Write("Vehicle/Input/SeatBeltLatched", 0); break;
        }
        bench.Step();
        foreach (var v in variables)
        {
            double value = v.Read();
            if (!double.IsFinite(value)) throw new InvalidOperationException("Non-finite trace value: " + v.Path);
            BinaryPrimitives.WriteInt64LittleEndian(bits, BitConverter.DoubleToInt64Bits(value));
            hash.AppendData(bits);
        }
    }
    result = new { Steps = 3000, Seconds = bench.Time, Variables = variables.Length,
        Sha256 = Convert.ToHexString(hash.GetHashAndReset()) };
}
var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
File.WriteAllText(args[1], json);
Console.WriteLine(json);
