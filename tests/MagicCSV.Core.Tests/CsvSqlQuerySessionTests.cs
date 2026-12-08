using System.Text;
using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class CsvSqlQuerySessionTests
{
    [Fact]
    public void ExecuteToCsv_supports_join_group_by_and_ordering()
    {
        using var session = new CsvSqlQuerySession();
        using var customers = Utf8("customer_id,name\n1,Ada\n2,Lin\n");
        using var orders = Utf8("customer_id,total\n1,12\n1,8\n2,5\n");
        using var output = new MemoryStream();

        session.AddCsv("customers.csv", customers, TestContext.Current.CancellationToken);
        session.AddCsv("orders.csv", orders, TestContext.Current.CancellationToken);
        var result = session.ExecuteToCsv(
            "SELECT c.name, COUNT(*) AS order_count, SUM(o.total) AS total FROM customers c JOIN orders o USING(customer_id) GROUP BY c.name ORDER BY c.name",
            output,
            TestContext.Current.CancellationToken);

        Assert.Equal(new CsvSqlQueryResult(3, 2), result);
        Assert.Equal(
            [["name", "order_count", "total"], ["Ada", "2", "20"], ["Lin", "1", "5"]],
            CsvParser.Parse(Encoding.UTF8.GetString(output.ToArray())));
    }

    [Fact]
    public void AddCsv_normalizes_duplicate_headers_and_keeps_extra_fields()
    {
        using var session = new CsvSqlQuerySession();
        using var input = Utf8("id,id\n1,2,3\n");
        using var output = new MemoryStream();

        var table = session.AddCsv("my data.csv", input, TestContext.Current.CancellationToken);
        session.ExecuteToCsv("SELECT * FROM my_data", output, TestContext.Current.CancellationToken);

        Assert.Equal("my_data", table.Name);
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(1, table.RowCount);
        Assert.Equal(
            [["id", "id_2", "Column3"], ["1", "2", "3"]],
            CsvParser.Parse(Encoding.UTF8.GetString(output.ToArray())));
    }

    [Theory]
    [InlineData("DELETE FROM customers")]
    [InlineData("SELECT 1; DELETE FROM customers")]
    [InlineData("/* comment */ PRAGMA table_info(customers)")]
    public void ExecuteToCsv_rejects_non_select_and_multiple_statements(string sql)
    {
        using var session = new CsvSqlQuerySession();
        using var output = new MemoryStream();

        Assert.Throws<InvalidOperationException>(() =>
            session.ExecuteToCsv(sql, output, TestContext.Current.CancellationToken));
        Assert.Empty(output.ToArray());
    }

    [Fact]
    public void Read_only_cte_cannot_modify_tables()
    {
        using var session = new CsvSqlQuerySession();
        using var input = Utf8("id\n1\n");
        using var output = new MemoryStream();
        session.AddCsv("customers.csv", input, TestContext.Current.CancellationToken);

        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() =>
            session.ExecuteToCsv(
                "WITH candidates AS (SELECT id FROM customers) DELETE FROM customers WHERE id IN (SELECT id FROM candidates)",
                output,
                TestContext.Current.CancellationToken));

        output.SetLength(0);
        session.ExecuteToCsv("SELECT * FROM customers", output, TestContext.Current.CancellationToken);
        Assert.Equal([["id"], ["1"]], CsvParser.Parse(Encoding.UTF8.GetString(output.ToArray())));
    }

    private static MemoryStream Utf8(string text) => new(Encoding.UTF8.GetBytes(text));
}
