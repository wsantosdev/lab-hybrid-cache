using System.Text.Json;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

await ProductDatabase.SeedAsync();

BenchmarkRunner.Run<CachingBenchmarks>();

[MemoryDiagnoser]
public class CachingBenchmarks
{
    private ServiceProvider _provider = null!;
    private NpgsqlDataSource _dataSource = null!;
    private HybridCache _hybridCache = null!;
    private IDistributedCache _distributedCache = null!;
    private SamplePayload _testData = null!;

    private const string HybridKey = "hybrid:product:1";
    private const string DistributedKey = "dist:product:1";

    [GlobalSetup]
    public async Task Setup()
    {
        var services = new ServiceCollection();

        services.AddStackExchangeRedisCache(options =>
        {
            options.Configuration = "localhost:6379";
        });

        services.AddHybridCache();

        _provider = services.BuildServiceProvider();
        _hybridCache = _provider.GetRequiredService<HybridCache>();
        _distributedCache = _provider.GetRequiredService<IDistributedCache>();

        _dataSource = NpgsqlDataSource.Create(ProductDatabase.ConnectionString);
        _testData = await ProductDatabase.GetProductAsync(_dataSource, ProductDatabase.ProductId);

        // Pre-warm both caches
        await _hybridCache.SetAsync(HybridKey, _testData);
        await _distributedCache.SetAsync(DistributedKey, JsonSerializer.SerializeToUtf8Bytes(_testData));
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _dataSource.Dispose();
        _provider.Dispose();
    }

    // 1. Standard Cache Hit (HybridCache serves from L1 Memory; IDistributedCache hits Redis)
    [Benchmark(Baseline = true)]
    public async Task<SamplePayload?> DistributedCache_Hit()
    {
        var bytes = await _distributedCache.GetAsync(DistributedKey);
        return bytes is null ? null : JsonSerializer.Deserialize<SamplePayload>(bytes);
    }

    [Benchmark]
    public async ValueTask<SamplePayload> HybridCache_L1_Hit()
    {
        return await _hybridCache.GetOrCreateAsync(
            HybridKey,
            _ => ValueTask.FromResult(_testData));
    }

    // 2. Cache Stampede Simulation (100 concurrent callers on a missing key)
    [Benchmark]
    public async Task DistributedCache_Stampede_100_Callers()
    {
        var key = $"dist:stampede:{Guid.NewGuid()}";
        var tasks = Enumerable.Range(0, 100).Select(async _ =>
        {
            var bytes = await _distributedCache.GetAsync(key);
            if (bytes is not null)
                return JsonSerializer.Deserialize<SamplePayload>(bytes);

            var product = await ProductDatabase.GetProductAsync(_dataSource, ProductDatabase.ProductId);
            await _distributedCache.SetAsync(key, JsonSerializer.SerializeToUtf8Bytes(product));
            return product;
        });

        await Task.WhenAll(tasks);
    }

    [Benchmark]
    public async Task HybridCache_Stampede_100_Callers()
    {
        var key = $"hybrid:stampede:{Guid.NewGuid()}";
        var tasks = Enumerable.Range(0, 100).Select(_ =>
            _hybridCache.GetOrCreateAsync(
                key,
                _dataSource,
                // Executes only once due to stampede protection
                static (dataSource, ct) => new ValueTask<SamplePayload>(
                    ProductDatabase.GetProductAsync(dataSource, ProductDatabase.ProductId, ct))).AsTask());

        await Task.WhenAll(tasks);
    }
}

public record SamplePayload(int Id, string Name, decimal Price, string[] Tags);
