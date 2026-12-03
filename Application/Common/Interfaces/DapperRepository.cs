using Dapper;
using System.Data;
using System.Reflection;

namespace Application.Common.Interfaces;

public class DapperRepository
{
    private readonly IDbConnection _connection;

    public DapperRepository(IDbConnection connection)
    {
        _connection = connection;
    }

    public IDbConnection Connection => _connection;

    public async Task<IEnumerable<T>> GetAllAsync<T>(string Query, List<DapperParam> Parameters = null, CommandType commandType = CommandType.Text)
    {
        DynamicParameters _parameters = new DynamicParameters();
        if (Parameters != null)
        {
            foreach (var Parameter in Parameters)
            {
                _parameters.Add(Parameter.Name.TrimStart('@'), Parameter.Value);
            }
        }


        return await _connection.QueryAsync<T>(Query, _parameters, commandType: commandType);
    }

    // Count and page are returned in one database round trip; only the requested rows are materialized.
    public async Task<(int Count, List<object> Rows)> GetReportPageAsync(
        string query, List<DapperParam> parameters, CancellationToken cancellationToken)
    {
        var values = new DynamicParameters();
        foreach (var parameter in parameters)
            values.Add(parameter.Name.TrimStart('@'), parameter.Value);
        using var result = await _connection.QueryMultipleAsync(
            new CommandDefinition(query, values, cancellationToken: cancellationToken));
        var count = await result.ReadSingleAsync<int>();
        var rows = (await result.ReadAsync<object>()).ToList();
        return (count, rows);
    }

    public async Task<List<object>> GetChartRowsAsync(string sql,List<DapperParam> parameters,CancellationToken ct)
    {
        var values=new DynamicParameters();
        foreach(var p in parameters)values.Add(p.Name.TrimStart('@'),p.Value);
        return (await _connection.QueryAsync<object>(new CommandDefinition(sql,values,cancellationToken:ct))).ToList();
    }

    public async Task Exec(string Query, List<DapperParam> Parameters = null,CommandType commandType=CommandType.Text)
    {
        DynamicParameters _parameters = new DynamicParameters();
        if (Parameters != null)
        {
            foreach (var Parameter in Parameters)
            {
                _parameters.Add(Parameter.Name.TrimStart('@'), Parameter.Value);
            }
        }
        await _connection.ExecuteAsync(Query, _parameters,commandType:commandType);
    }
}

public class DapperParam
{
    public string Name { get; set; }
    public object Value { get; set; }
    public DapperParam()
    {
        
    }
    public DapperParam(string name,object value)
    {
        Name=name;
        Value=value;
    }
}