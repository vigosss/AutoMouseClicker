using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace Ming_AutoClicker.Models
{
    /// <summary>
    /// 宏动作类型枚举
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ActionType
    {
        FindImage,
        Wait,
        MouseClick,
        MouseScroll,
        KeyPress,
        ExecuteMacro,
        FindColor,
        Flow
    }

    /// <summary>
    /// 宏动作基类 - 所有宏动作的抽象基类
    /// </summary>
    public abstract class MacroAction
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public bool Enabled { get; set; } = true;
        public bool Breakpoint { get; set; }
        public ObservableCollection<MacroAction> Children { get; set; } = [];
        public ObservableCollection<MacroAction> ElseChildren { get; set; } = [];

        /// <summary>
        /// 动作执行顺序
        /// </summary>
        public int Order { get; set; }

        /// <summary>
        /// 用户为该步骤填写的说明
        /// </summary>
        public string Note { get; set; } = string.Empty;

        /// <summary>
        /// 动作类型
        /// </summary>
        public abstract ActionType Type { get; }

        /// <summary>
        /// 获取动作描述
        /// </summary>
        public abstract string GetDescription();

        // Undo, snapshots and persistence preserve identity. Pasting into the same
        // macro explicitly allocates fresh IDs through MacroTree.RenewIds.
        public virtual MacroAction Clone()
        {
            var copy = (MacroAction)MemberwiseClone();
            copy.Children = new(Children.Select(child => child.Clone()));
            copy.ElseChildren = new(ElseChildren.Select(child => child.Clone()));
            return copy;
        }

        [JsonIgnore]
        public string Description => GetDescription();
    }

    public abstract class ClickableMacroAction : MacroAction
    {
        /// <summary>Milliseconds between button down and up. Zero sends both events together.</summary>
        public int HoldDurationMs { get; set; }
        internal virtual bool UsesClickHold => true;
    }
}
