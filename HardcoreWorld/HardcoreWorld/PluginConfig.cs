using System;
using System.IO;
using Newtonsoft.Json;
using TShockAPI;

namespace HardcoreWorld
{
    /// <summary>
    /// 設定ファイル（JSON）。
    /// 保存先は TShock.SavePath/&lt;プラグイン名&gt;/config.json。
    /// </summary>
    public sealed class PluginConfig
    {
        public static string DirectoryPath
        {
            get
            {
                string root = string.IsNullOrEmpty(TShock.SavePath)
                    ? AppContext.BaseDirectory
                    : TShock.SavePath;

                return Path.Combine(root, Plugin.PluginName);
            }
        }

        public static string FilePath => Path.Combine(DirectoryPath, "config.json");

        /// <summary>プラグイン全体の有効・無効。</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// 起動時・リロード時に TShock の推奨設定をメモリ上で強制する。
        /// HardcoreOnly / SSC / RequireLogin / BanOnHardcoreDeath=false など。
        /// </summary>
        public bool EnforceRecommendedSettings { get; set; } = true;

        /// <summary>ハードコア（difficulty=2）以外の参加を拒否する。</summary>
        public bool RequireHardcore { get; set; } = true;

        /// <summary>死亡したハードコアプレイヤーを即座にキックする。</summary>
        public bool KickOnDeath { get; set; } = true;

        /// <summary>
        /// 死亡を検知してから全員をキックするまでの待ち時間（秒）。
        /// 死亡演出やチャットが届くように少し空ける。
        /// </summary>
        public int RotationDelaySeconds { get; set; } = 3;

        /// <summary>
        /// 全員をキックしてから、実際にワールドを生成するまでの最大待ち時間（秒）。
        /// 切断処理と SSC の保存が終わるのを待つ。0 以下なら 15 秒。
        /// </summary>
        public int DrainTimeoutSeconds { get; set; } = 15;

        /// <summary>古いワールドをアーカイブする。false なら削除する。</summary>
        public bool ArchiveOldWorld { get; set; } = true;

        /// <summary>アーカイブ先のサブフォルダ名（ワールドファイルと同じ階層）。</summary>
        public string ArchiveFolderName { get; set; } = "HardcoreArchive";

        /// <summary>保持するアーカイブ数。0 は無制限。</summary>
        public int MaxArchivedWorlds { get; set; } = 20;

        /// <summary>
        /// ワールド変更時に全アカウントの SSC キャラクターを消去する。
        /// これにより誰が入っても新しいキャラクターから始まる。
        /// </summary>
        public bool ResetAllSscOnRotation { get; set; } = true;

        /// <summary>
        /// 元のワールドと同じ特殊シード設定（drunk, getfixedboi など）を維持する。
        /// false にすると通常シードのワールドになる。
        /// </summary>
        public bool PreserveSpecialSeedOptions { get; set; } = true;

        /// <summary>
        /// 新しいワールド名。{name} は元の名前、{run} は通し番号に置換される。
        /// 例: "{name} #{run}"
        /// </summary>
        public string WorldNameFormat { get; set; } = "{name}";

        /// <summary>死亡時に本人へ表示するキック理由。</summary>
        public string DeathKickMessage { get; set; } =
            "ハードコアキャラが死亡しました。新しいワールドを生成します。";

        /// <summary>ワールド再生成時に全員へ表示するキック理由。</summary>
        public string RotationKickMessage { get; set; } =
            "ワールドを更新しています。少し待って再接続してください。";

        /// <summary>非ハードコアキャラの参加を拒否するときの理由。</summary>
        public string NonHardcoreKickMessage { get; set; } =
            "このサーバーはハードコアキャラ専用です。";

        /// <summary>参加時の案内。空なら表示しない。</summary>
        public string WelcomeMessage { get; set; } =
            "ハードコア専用サーバーです。死亡すると新しいワールドが生成されます。";

        /// <summary>死亡時に全員へアナウンスする。</summary>
        public bool AnnounceRotation { get; set; } = true;

        public static PluginConfig Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    var created = new PluginConfig();
                    created.Save();
                    return created;
                }

                string json = File.ReadAllText(FilePath);
                var config = JsonConvert.DeserializeObject<PluginConfig>(json);
                return config ?? new PluginConfig();
            }
            catch (Exception ex)
            {
                TShock.Log.ConsoleError(
                    $"[{Plugin.PluginName}] 設定の読み込みに失敗しました: {ex.Message}");

                return new PluginConfig();
            }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                File.WriteAllText(
                    FilePath,
                    JsonConvert.SerializeObject(this, Formatting.Indented));
            }
            catch (Exception ex)
            {
                TShock.Log.ConsoleError(
                    $"[{Plugin.PluginName}] 設定の保存に失敗しました: {ex.Message}");
            }
        }

        /// <summary>値の範囲を補正する。</summary>
        public void Normalize()
        {
            if (RotationDelaySeconds < 0)
                RotationDelaySeconds = 0;
            if (RotationDelaySeconds > 300)
                RotationDelaySeconds = 300;

            if (DrainTimeoutSeconds <= 0)
                DrainTimeoutSeconds = 15;
            if (DrainTimeoutSeconds > 300)
                DrainTimeoutSeconds = 300;

            if (MaxArchivedWorlds < 0)
                MaxArchivedWorlds = 0;

            if (string.IsNullOrWhiteSpace(ArchiveFolderName))
                ArchiveFolderName = "HardcoreArchive";

            if (string.IsNullOrWhiteSpace(WorldNameFormat))
                WorldNameFormat = "{name}";
        }
    }
}
