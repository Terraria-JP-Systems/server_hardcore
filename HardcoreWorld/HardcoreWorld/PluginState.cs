using System;
using System.IO;
using Newtonsoft.Json;
using TShockAPI;

namespace HardcoreWorld
{
    /// <summary>
    /// 再起動をまたいで保持する実行状態。
    /// config.json とは分けて state.json に保存する。
    /// </summary>
    public sealed class PluginState
    {
        public static string FilePath =>
            Path.Combine(PluginConfig.DirectoryPath, "state.json");

        /// <summary>これまでに生成したワールドの通し番号。</summary>
        public int RunNumber { get; set; }

        /// <summary>最後に再生成した日時（UTC, ISO 8601）。</summary>
        public string LastRotationUtc { get; set; }

        /// <summary>現在使用しているワールドファイル。</summary>
        public string LastWorldPath { get; set; }

        /// <summary>最後に生成したワールドのシード。</summary>
        public string LastSeed { get; set; }

        public static PluginState Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                    return new PluginState();

                string json = File.ReadAllText(FilePath);
                return JsonConvert.DeserializeObject<PluginState>(json) ?? new PluginState();
            }
            catch (Exception ex)
            {
                TShock.Log.ConsoleError(
                    $"[{Plugin.PluginName}] state.json の読み込みに失敗しました: {ex.Message}");

                return new PluginState();
            }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(PluginConfig.DirectoryPath);
                File.WriteAllText(
                    FilePath,
                    JsonConvert.SerializeObject(this, Formatting.Indented));
            }
            catch (Exception ex)
            {
                TShock.Log.ConsoleError(
                    $"[{Plugin.PluginName}] state.json の保存に失敗しました: {ex.Message}");
            }
        }
    }
}
