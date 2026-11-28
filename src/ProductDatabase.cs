using Npgsql;

public static class ProductDatabase
{
    // Pool limited below Postgres' default max_connections (100) so the 100-caller stampede
    // waits for connections instead of failing with "too many clients".
    public const string ConnectionString =
        "Host=localhost;Port=5432;Database=lab;Username=lab;Password=lab;Maximum Pool Size=50";

    public const int ProductId = 1;

    public static async Task SeedAsync()
    {
        await using var dataSource = NpgsqlDataSource.Create(ConnectionString);
        await using var command = dataSource.CreateCommand("""
            CREATE TABLE IF NOT EXISTS product (
                id    INTEGER PRIMARY KEY,
                name  TEXT          NOT NULL,
                price NUMERIC(10,2) NOT NULL,
                tags  TEXT[]        NOT NULL
            );

            INSERT INTO product (id, name, price, tags)
            VALUES (@id, @name, @price, @tags)
            ON CONFLICT (id) DO UPDATE SET
                name  = EXCLUDED.name,
                price = EXCLUDED.price,
                tags  = EXCLUDED.tags;
            """);
        command.Parameters.AddWithValue("id", ProductId);
        command.Parameters.AddWithValue("name", "Mechanical Keyboard");
        command.Parameters.AddWithValue("price", 149.99m);
        command.Parameters.AddWithValue("tags", Enumerable.Repeat("Tag", 20).ToArray());
        await command.ExecuteNonQueryAsync();
    }

    public static async Task<SamplePayload> GetProductAsync(NpgsqlDataSource dataSource, int id, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("SELECT id, name, price, tags FROM product WHERE id = @id");
        command.Parameters.AddWithValue("id", id);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException($"Product {id} not found. Was the database seeded?");

        return new SamplePayload(
            reader.GetInt32(0),
            reader.GetString(1),
            reader.GetDecimal(2),
            reader.GetFieldValue<string[]>(3));
    }
}
