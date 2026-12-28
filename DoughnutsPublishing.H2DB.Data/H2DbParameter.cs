using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace DoughnutsPublishing.H2DB.Data;

/// <summary>
/// A named parameter, written <c>@name</c> in SQL. The .NET type of <see cref="Value"/> decides what is sent;
/// <see cref="DbType"/> is only a description.
/// </summary>
public sealed class H2DbParameter : DbParameter
{
    private string _name = string.Empty;
    private DbType? _dbType;

    public H2DbParameter() { }
    public H2DbParameter(string name, object? value) { ParameterName = name; Value = value; }

    [AllowNull] public override string ParameterName { get => _name; set => _name = value ?? string.Empty; }
    public override object? Value { get; set; }
    public override DbType DbType { get => _dbType ?? DbType.Object; set => _dbType = value; }
    public override void ResetDbType() => _dbType = null;
    public override bool IsNullable { get; set; }
    public override int Size { get; set; }
    [AllowNull] public override string SourceColumn { get; set; } = string.Empty;
    public override bool SourceColumnNullMapping { get; set; }
    public override ParameterDirection Direction
    {
        get => ParameterDirection.Input;
        set { if (value != ParameterDirection.Input) throw new NotSupportedException("H2 parameters are input only."); }
    }

    internal string PlainName => _name.TrimStart('@');
}

public sealed class H2DbParameterCollection : DbParameterCollection
{
    private readonly List<H2DbParameter> _items = [];

    public override int Count => _items.Count;
    public override object SyncRoot => ((ICollection)_items).SyncRoot;

    public H2DbParameter Add(H2DbParameter parameter) { _items.Add(parameter); return parameter; }
    public H2DbParameter AddWithValue(string name, object? value) => Add(new H2DbParameter(name, value));
    public override int Add(object value) { _items.Add(Cast(value)); return _items.Count - 1; }
    public override void AddRange(Array values) { foreach (var v in values) Add(v!); }
    public override void Clear() => _items.Clear();
    public override bool Contains(object value) => _items.Contains(value);
    public override bool Contains(string value) => IndexOf(value) >= 0;
    public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
    public override IEnumerator GetEnumerator() => _items.GetEnumerator();
    public override int IndexOf(object value) => value is H2DbParameter p ? _items.IndexOf(p) : -1;
    public override int IndexOf(string parameterName)
    {
        var name = parameterName.TrimStart('@');
        var exact = _items.FindIndex(p => p.PlainName == name);
        return exact >= 0 ? exact : _items.FindIndex(p => p.PlainName.Equals(name, StringComparison.OrdinalIgnoreCase));
    }
    public override void Insert(int index, object value) => _items.Insert(index, Cast(value));
    public override void Remove(object value) => _items.Remove(Cast(value));
    public override void RemoveAt(int index) => _items.RemoveAt(index);
    public override void RemoveAt(string parameterName) => _items.RemoveAt(Require(parameterName));
    protected override DbParameter GetParameter(int index) => _items[index];
    protected override DbParameter GetParameter(string parameterName) => _items[Require(parameterName)];
    protected override void SetParameter(int index, DbParameter value) => _items[index] = Cast(value);
    protected override void SetParameter(string parameterName, DbParameter value) => _items[Require(parameterName)] = Cast(value);

    private int Require(string name) => IndexOf(name) is >= 0 and var i ? i : throw new ArgumentException($"There is no parameter '{name}'.", nameof(name));
    private static H2DbParameter Cast(object value) => value as H2DbParameter ?? throw new InvalidCastException("Only H2DbParameter objects can be added.");
}
