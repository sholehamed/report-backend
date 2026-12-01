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
                _parameters.Add($"@{Parameter.Name}", Parameter.Value);
            }
        }


        return await _connection.QueryAsync<T>(Query, _parameters, commandType: commandType);
    }

    public async Task Exec(string Query, List<DapperParam> Parameters = null,CommandType commandType=CommandType.Text)
    {
        DynamicParameters _parameters = new DynamicParameters();
        if (Parameters != null)
        {
            foreach (var Parameter in Parameters)
            {
                _parameters.Add($"@{Parameter.Name}", Parameter.Value);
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