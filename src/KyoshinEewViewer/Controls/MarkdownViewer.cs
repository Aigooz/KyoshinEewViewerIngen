using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.VisualTree;
using LiveMarkdown.Avalonia;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;
using KyoshinEewViewer.Core;

namespace KyoshinEewViewer.Controls;

/// <summary>
/// LiveMarkdown.Avalonia の MarkdownRenderer をラップし、
/// avares:// リソースや文字列リテラルからの Markdown 表示を扱いやすくするラッパーコントロール
/// </summary>
public class MarkdownViewer : ContentControl
{
	public static readonly StyledProperty<string?> SourceProperty =
		AvaloniaProperty.Register<MarkdownViewer, string?>(nameof(Source));

	public static readonly StyledProperty<string?> MarkdownProperty =
		AvaloniaProperty.Register<MarkdownViewer, string?>(nameof(Markdown));

	/// <summary>
	/// true のとき、Markdown のパイプ表を折り返し可能な箇条書きへ変換する。
	/// 幅の狭いモバイル画面で表の列が潰れて文字が重なるのを避けるためのもの。
	/// </summary>
	public static readonly StyledProperty<bool> CompactTablesProperty =
		AvaloniaProperty.Register<MarkdownViewer, bool>(nameof(CompactTables));

	/// <summary>
	/// 表示する Markdown のリソース URI (例: avares://... )
	/// 設定されている場合は <see cref="Markdown"/> より優先される
	/// </summary>
	public string? Source
	{
		get => GetValue(SourceProperty);
		set => SetValue(SourceProperty, value);
	}

	/// <summary>
	/// 表示する Markdown テキスト
	/// </summary>
	public string? Markdown
	{
		get => GetValue(MarkdownProperty);
		set => SetValue(MarkdownProperty, value);
	}

	/// <summary>
	/// パイプ表を折り返し可能な箇条書きへ変換するかどうか (モバイル向け)
	/// </summary>
	public bool CompactTables
	{
		get => GetValue(CompactTablesProperty);
		set => SetValue(CompactTablesProperty, value);
	}

	private readonly ObservableStringBuilder _builder = new();
	private readonly MarkdownRenderer _renderer;

	public MarkdownViewer()
	{
		_renderer = new MarkdownRenderer { MarkdownBuilder = _builder };
		_renderer.LinkClick += (_, e) =>
		{
			if (e.HRef is { } href)
				UrlOpener.OpenUrl(href.ToString());
		};
		AttachLinkClickWorkaround(_renderer);
		Content = _renderer;
	}

	private static readonly FieldInfo? PressingLinkField =
		typeof(MarkdownTextBlock).GetField("pressingLink", BindingFlags.NonPublic | BindingFlags.Instance);
	private static readonly FieldInfo? PointerLinkField =
		typeof(MarkdownTextBlock).GetField("pointerLink", BindingFlags.NonPublic | BindingFlags.Instance);

	/// <summary>
	/// LiveMarkdown.Avalonia 2.2.0 のリンククリック不能バグの回避策<br/>
	/// MarkdownRenderer がテキスト選択のために PointerPressed でポインターを自身にキャプチャするため、
	/// LinkClick の発火元である MarkdownTextBlock.OnPointerReleased にイベントが届かずリンクが機能しない。
	/// リンク上での押下時のみキャプチャ先をテキストブロックに付け替えて解放イベントを届くようにする。
	/// ライブラリ側で修正されたら削除すること。
	/// </summary>
	private static void AttachLinkClickWorkaround(MarkdownRenderer renderer)
	{
		renderer.AddHandler(PointerPressedEvent, (_, e) =>
		{
			if (!ReferenceEquals(e.Pointer.Captured, renderer))
				return;

			var block = e.Source as MarkdownTextBlock
				?? renderer.GetVisualsAt(e.GetPosition(renderer)).OfType<MarkdownTextBlock>().FirstOrDefault();

			if (block is not null && block.Classes.Contains(":pointerover-link"))
				e.Pointer.Capture(block);
		}, RoutingStrategies.Bubble, handledEventsToo: true);

		// レンダラーのキャプチャで MarkdownTextBlock に PointerExited が飛び内部の pointerLink が
		// null 化されるため、解放時のリンク判定 (pressingLink == pointerLink) が成立するよう
		// トンネル段階 (OnPointerReleased より前) で押下時のリンクを復元する
		renderer.AddHandler(PointerReleasedEvent, (_, e) =>
		{
			var block = e.Pointer.Captured as MarkdownTextBlock ?? e.Source as MarkdownTextBlock;
			// ドラッグ中の PointerMoved は疑似クラスを更新するため、リンク外で離した場合は復元しない
			if (block is null || !block.Classes.Contains(":pointerover-link"))
				return;

			var pressingLink = PressingLinkField?.GetValue(block);
			if (pressingLink is not null)
				PointerLinkField?.SetValue(block, pressingLink);
		}, RoutingStrategies.Tunnel, handledEventsToo: true);
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (change.Property == SourceProperty || change.Property == MarkdownProperty || change.Property == CompactTablesProperty)
			UpdateContent();
	}

	private void UpdateContent()
	{
		_builder.Clear();
		var text = !string.IsNullOrEmpty(Source) ? LoadFromSource(Source!) : Markdown;
		if (!string.IsNullOrEmpty(text))
			_builder.Append(CompactTables ? CompactMarkdownTables(text) : text);
	}

	/// <summary>
	/// パイプ表を「- **{列1}**: {列2} · {列3}」形式の箇条書きへ変換する。
	/// 列の少ない単純な表のみ対象とし、それ以外の行はそのまま残す。
	/// </summary>
	private static string CompactMarkdownTables(string text)
	{
		var lines = text.Replace("\r\n", "\n").Split('\n');
		var builder = new StringBuilder(text.Length);
		for (var i = 0; i < lines.Length; i++)
		{
			var trimmed = lines[i].TrimStart();
			if (!trimmed.StartsWith('|') || !trimmed.Contains('|'))
			{
				builder.AppendLine(lines[i]);
				continue;
			}

			var rows = new List<string[]>();
			var start = i;
			while (i < lines.Length)
			{
				var rowTrimmed = lines[i].TrimStart();
				if (!rowTrimmed.StartsWith('|') || !rowTrimmed.Contains('|'))
					break;
				rows.Add(SplitTableRow(lines[i]));
				i++;
			}
			i--;

			var isTable = rows.Count >= 2 && rows[1].Length > 0 &&
				rows[1].All(c => c.Length > 0 && c.All(ch => ch is '-' or ':' or ' '));
			if (!isTable)
			{
				for (var r = 0; r < rows.Count; r++)
					builder.AppendLine(lines[start + r]);
				continue;
			}

			for (var r = 2; r < rows.Count; r++)
			{
				var cells = rows[r];
				var bullet = new StringBuilder("- **").Append(cells[0]).Append("**");
				var tail = cells.Skip(1).Where(c => c.Length > 0).ToArray();
				if (tail.Length > 0)
					bullet.Append('：').Append(string.Join(" · ", tail));
				builder.AppendLine(bullet.ToString());
			}
		}
		return builder.ToString();
	}

	private static string[] SplitTableRow(string line)
	{
		var value = line.Trim();
		if (value.StartsWith('|'))
			value = value[1..];
		if (value.EndsWith('|'))
			value = value[..^1];
		return value.Split('|').Select(c => c.Trim()).ToArray();
	}

	private static string? LoadFromSource(string source)
	{
		try
		{
			using var stream = AssetLoader.Open(new Uri(source, UriKind.Absolute));
			using var reader = new StreamReader(stream);
			return reader.ReadToEnd();
		}
		catch (Exception ex)
		{
			AppLog.Default.LogWarning(ex, "Markdown リソース {Source} の読み込みに失敗しました", source);
			return null;
		}
	}
}
