using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ming_AutoClicker.Models;

namespace Ming_AutoClicker.Services
{
    /// <summary>
    /// 宏存储服务 - 负责宏配置的 JSON 读写
    /// </summary>
    public class MacroStorageService
    {
        private readonly string _dataDirectory;
        private readonly JsonSerializerOptions _jsonOptions;

        public string DataDirectory => _dataDirectory;

        // Until a complete load succeeds, the in-memory list cannot prove that a
        // screenshot is orphaned: an unreadable macro may still reference it.
        public bool LastLoadCompleted { get; private set; }

        public MacroStorageService(string? dataDirectory = null)
        {
            // 数据存储目录
            _dataDirectory = dataDirectory ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data");
            
            // 确保目录存在
            if (!Directory.Exists(_dataDirectory))
            {
                Directory.CreateDirectory(_dataDirectory);
            }

            // JSON 序列化选项
            _jsonOptions = new JsonSerializerOptions
            {
                AllowDuplicateProperties = false,
                MaxDepth = 128,
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            
            // 添加多态类型转换器
            _jsonOptions.Converters.Add(new MacroActionConverter());
        }

        /// <summary>
        /// 保存宏配置到文件（原子写入，防止崩溃导致数据损坏）
        /// </summary>
        /// <param name="profile">宏配置</param>
        /// <returns>保存的文件路径</returns>
        public string Save(MacroProfile profile)
        {
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));

            CheckStructure(profile);
            var fileName = GetSafeFileName(profile.Name, profile.Id);
            var filePath = Path.Combine(_dataDirectory, fileName);
            profile.SchemaVersion = MacroProfile.CurrentSchemaVersion;
            WriteProfile(profile, filePath);
            CleanupOldFiles(profile.Id, fileName);
            return filePath;
        }

        private static void CheckStructure(MacroProfile profile)
        {
            if (!MacroTreeValidator.TryValidateStructure(profile, out var error))
                throw new InvalidDataException(error);
        }

        private void WriteProfile(MacroProfile profile, string filePath, string? backupPath = null)
        {
            var json = JsonSerializer.Serialize(profile, _jsonOptions);

            // 原子写入：先在同一目录完整写入临时文件并刷盘，再替换目标文件。
            var tempFile = filePath + $".{Guid.NewGuid():N}.tmp";

            try
            {
                using (var stream = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }

                if (backupPath != null)
                {
                    // The original stays in place until the new copy has passed a full round trip.
                    var readBack = JsonSerializer.Deserialize<MacroProfile>(File.ReadAllText(tempFile), _jsonOptions);
                    if (readBack == null || JsonSerializer.Serialize(readBack, _jsonOptions) != json)
                        throw new InvalidDataException(LocalizationService.Current.Format("MacroFileInvalid", filePath));
                    CheckStructure(readBack);
                    File.Replace(tempFile, filePath, backupPath);
                }
                else File.Move(tempFile, filePath, overwrite: true);
            }
            catch
            {
                try { File.Delete(tempFile); } catch { /* 忽略清理失败 */ }
                throw;
            }
        }

        /// <summary>
        /// 清理该宏 ID 的旧文件（文件名不匹配当前名称的）
        /// </summary>
        private void CleanupOldFiles(string profileId, string currentFileName)
        {
            try
            {
                var files = Directory.GetFiles(_dataDirectory, $"*_{profileId}.json");
                foreach (var file in files)
                {
                    var name = Path.GetFileName(file);
                    if (!name.Equals(currentFileName, StringComparison.OrdinalIgnoreCase) &&
                        Load(file).Id == profileId)
                    {
                        // 文件名不一致，说明宏被重命名了，删除旧文件
                        File.Delete(file);
                    }
                }
            }
            catch
            {
                // 清理失败不影响保存流程
            }
        }

        /// <summary>
        /// 从文件加载宏配置
        /// </summary>
        /// <param name="filePath">文件路径</param>
        /// <returns>宏配置</returns>
        public MacroProfile Load(string filePath)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException(
                    LocalizationService.Current.Format("MacroFileNotFound", filePath));

            using var document = JsonDocument.Parse(File.ReadAllText(filePath),
                new JsonDocumentOptions { MaxDepth = _jsonOptions.MaxDepth });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Actions", out _) ||
                !root.TryGetProperty("Id", out _))
                throw new InvalidDataException(
                    LocalizationService.Current.Format("MacroFileInvalid", filePath));
            var profile = root.Deserialize<MacroProfile>(_jsonOptions)!;
            CheckStructure(profile);
            if (!root.TryGetProperty("SchemaVersion", out _) || profile.SchemaVersion == 1)
            {
                // Old action lists already have the desired root order. Property initializers
                // allocate IDs for the legacy nodes and leave the old click/miss policies intact.
                profile.SchemaVersion = MacroProfile.CurrentSchemaVersion;
                var path = Path.GetFullPath(filePath);
                if (string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(Path.GetFullPath(_dataDirectory)),
                    StringComparison.OrdinalIgnoreCase))
                {
                    var backups = Directory.CreateDirectory(Path.Combine(_dataDirectory, "Backups"));
                    var backup = Path.Combine(backups.FullName, $"{Path.GetFileNameWithoutExtension(path)}.{Guid.NewGuid():N}.v1.json");
                    WriteProfile(profile, path, backup);
                }
            }
            return profile;
        }

        /// <summary>
        /// 根据 ID 加载宏配置
        /// </summary>
        /// <param name="id">宏 ID</param>
        /// <returns>宏配置，如果不存在返回 null</returns>
        public MacroProfile? LoadById(string id)
        {
            var files = GetMacroFiles();
            
            foreach (var file in files)
            {
                try
                {
                    var profile = Load(file);
                    if (profile.Id == id)
                        return profile;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"加载宏文件失败，已跳过: {file}, 错误: {ex.Message}");
                }
            }

            return null;
        }

        /// <summary>
        /// 获取所有保存的宏配置
        /// </summary>
        /// <returns>宏配置列表</returns>
        public List<MacroProfile> LoadAll()
        {
            LastLoadCompleted = false;
            var profiles = new List<MacroProfile>();
            
            if (!Directory.Exists(_dataDirectory))
            {
                LastLoadCompleted = true;
                return profiles;
            }

            var files = GetMacroFiles();
            var complete = true;
            
            foreach (var file in files)
            {
                try
                {
                    var profile = Load(file);
                    profiles.Add(profile);
                }
                catch (Exception ex)
                {
                    complete = false;
                    System.Diagnostics.Debug.WriteLine($"加载宏文件失败，已跳过: {file}, 错误: {ex.Message}");
                }
            }

            // 新版本按持久化顺序加载；旧数据尚无顺序时保持原来的更新时间排序。
            profiles.Sort((a, b) =>
            {
                if (a.SortOrder.HasValue && b.SortOrder.HasValue)
                    return a.SortOrder.Value.CompareTo(b.SortOrder.Value);
                if (a.SortOrder.HasValue) return -1;
                if (b.SortOrder.HasValue) return 1;
                return b.UpdatedAt.CompareTo(a.UpdatedAt);
            });
            
            LastLoadCompleted = complete;
            return profiles;
        }

        /// <summary>
        /// 删除宏配置
        /// </summary>
        /// <param name="id">宏 ID</param>
        /// <returns>是否删除成功</returns>
        public bool Delete(string id)
        {
            var files = GetMacroFiles();
            
            foreach (var file in files)
            {
                try
                {
                    var profile = Load(file);
                    if (profile.Id == id)
                    {
                        File.Delete(file);
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"删除宏文件失败，已跳过: {file}, 错误: {ex.Message}");
                }
            }

            return false;
        }

        private string[] GetMacroFiles() => Directory.GetFiles(_dataDirectory, "*.json")
            .Where(path => !string.Equals(Path.GetFileName(path), "recordings.json", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        /// <summary>
        /// 批量保存宏配置（每个宏单独保存为一个文件）
        /// </summary>
        /// <param name="profiles">宏配置列表</param>
        public void SaveMacros(IEnumerable<MacroProfile> profiles)
        {
            if (profiles == null)
                throw new ArgumentNullException(nameof(profiles));

            var orderedProfiles = new List<MacroProfile>(profiles);
            for (var index = 0; index < orderedProfiles.Count; index++)
            {
                var profile = orderedProfiles[index];
                profile.SortOrder = index;
                Save(profile);
            }
        }

        /// <summary>
        /// 加载所有宏配置（LoadAll 的别名，语义更清晰）
        /// </summary>
        /// <returns>宏配置列表</returns>
        public List<MacroProfile> LoadMacros()
        {
            return LoadAll();
        }

        /// <summary>
        /// 生成合法的文件名
        /// </summary>
        private string GetSafeFileName(string name, string id)
        {
            // 移除非法字符
            var safeName = string.Join("_", name.Split(Path.GetInvalidFileNameChars()));
            
            // 限制长度
            if (safeName.Length > 50)
                safeName = safeName.Substring(0, 50);
            
            // 添加 ID 后缀确保唯一性
            return $"{safeName}_{id}.json";
        }
    }

    /// <summary>
    /// MacroAction 多态 JSON 转换器
    /// </summary>
    public class MacroActionConverter : JsonConverter<MacroAction>
    {
        public override MacroAction Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            
            // 读取类型字段
            if (!root.TryGetProperty("Type", out var typeProp))
                throw new JsonException(LocalizationService.Current.GetString("MacroMissingType"));

            var typeString = typeProp.GetString();
            
            // 根据类型反序列化（忽略大小写，提高容错性）
            if (string.Equals(typeString, "FindImage", StringComparison.OrdinalIgnoreCase))
            {
                var action = JsonSerializer.Deserialize<FindImageAction>(root.GetRawText(), options)!;
                // Missing fields have legacy defaults, but explicit null containers would break editor cloning.
                if (action.SearchScope == null || action.IgnoredRegions == null || action.AlternateTemplates == null ||
                    action.IgnoredRegions.Any(region => region == null) ||
                    action.AlternateTemplates.Any(template => template == null || template.IgnoredRegions == null ||
                        template.IgnoredRegions.Any(region => region == null)))
                    throw new JsonException(LocalizationService.Current.GetString("MacroInvalidFindImage"));
                return action;
            }
            if (string.Equals(typeString, "FindColor", StringComparison.OrdinalIgnoreCase))
            {
                var action = JsonSerializer.Deserialize<FindColorAction>(root.GetRawText(), options)!;
                if (action.SearchScope == null)
                    throw new JsonException(LocalizationService.Current.GetString("MacroInvalidFindColor"));
                return action;
            }
            if (string.Equals(typeString, "Wait", StringComparison.OrdinalIgnoreCase))
                return JsonSerializer.Deserialize<WaitAction>(root.GetRawText(), options)!;
            if (string.Equals(typeString, "MouseClick", StringComparison.OrdinalIgnoreCase))
                return JsonSerializer.Deserialize<MouseClickAction>(root.GetRawText(), options)!;
            if (string.Equals(typeString, "MouseScroll", StringComparison.OrdinalIgnoreCase))
                return JsonSerializer.Deserialize<MouseScrollAction>(root.GetRawText(), options)!;
            if (string.Equals(typeString, "KeyPress", StringComparison.OrdinalIgnoreCase))
                return JsonSerializer.Deserialize<KeyPressAction>(root.GetRawText(), options)!;
            if (string.Equals(typeString, "ExecuteMacro", StringComparison.OrdinalIgnoreCase))
                return JsonSerializer.Deserialize<ExecuteMacroAction>(root.GetRawText(), options)!;
            if (string.Equals(typeString, "Flow", StringComparison.OrdinalIgnoreCase))
            {
                var action = root.Deserialize<FlowAction>(options)!;
                if (!root.TryGetProperty("Kind", out _) || !Enum.IsDefined(action.Kind))
                    throw new JsonException(LocalizationService.Current.GetString("NodeInvalidKind"));
                return action;
            }

            throw new JsonException(LocalizationService.Current.Format("ActionUnknownType", typeString));
        }

        public override void Write(Utf8JsonWriter writer, MacroAction value, JsonSerializerOptions options)
        {
            // 根据实际类型序列化
            JsonSerializer.Serialize(writer, value, value.GetType(), options);
        }
    }
}
