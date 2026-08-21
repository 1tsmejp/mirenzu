using System;
using System.IO;
using System.Text.Json;

namespace Mirenzu.Services
{
    /// <summary>Small typed JSON file store under %APPDATA%\Mirenzu, corrupt-file tolerant.</summary>
    public class JsonStore<T> where T : new()
    {
        private readonly string _path;

        public JsonStore(string fileName)
        {
            _path = Path.Combine(App.AppDataDir, fileName);
        }

        public T Load()
        {
            try
            {
                if (!File.Exists(_path))
                    return new T();
                var result = JsonSerializer.Deserialize<T>(File.ReadAllText(_path));
                return result != null ? result : new T();
            }
            catch (Exception ex)
            {
                App.Log($"JsonStore load {_path} failed, backing up: {ex.Message}");
                try { File.Copy(_path, _path + ".bad", overwrite: true); } catch { }
                return new T();
            }
        }

        public void Save(T value)
        {
            try
            {
                File.WriteAllText(_path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                App.Log($"JsonStore save {_path} failed: {ex.Message}");
            }
        }
    }
}
