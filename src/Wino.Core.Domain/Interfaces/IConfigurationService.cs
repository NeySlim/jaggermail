namespace Wino.Core.Domain.Interfaces;

public interface IConfigurationService
{
    bool Contains(string key);
    bool Remove(string key);

    void Set(string key, object value);
    T Get<T>(string key, T defaultValue = default);
}
