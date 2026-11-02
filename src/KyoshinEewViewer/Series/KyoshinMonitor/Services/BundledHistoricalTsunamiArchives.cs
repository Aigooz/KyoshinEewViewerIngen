using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using System;
using System.Linq;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

internal static class BundledHistoricalTsunamiArchives
{
	// JMA disaster report, printed pp. 4-5 (PDF pp. 6-7). Times are JST, not UTC.
	private static readonly JmaTsunamiArchive Noto = CreateNoto();

	internal static JmaTsunamiArchive? Find(HistoricalReplayHypocenter earthquake)
		=> JmaTsunamiArchiveService.Matches(Noto, earthquake) ? Noto : null;

	private static JmaTsunamiArchive CreateNoto()
	{
		string[] firstWarning = ["新潟県上中下越", "佐渡", "富山県", "石川県能登", "石川県加賀"];
		string[] firstAdvisory = ["北海道日本海沿岸南部", "青森県日本海沿岸", "秋田県", "山形県", "福井県", "京都府", "兵庫県北部", "鳥取県", "島根県出雲・石見", "隠岐", "山口県日本海沿岸"];
		string[] warning = ["山形県", "新潟県上中下越", "佐渡", "富山県", "石川県加賀", "福井県", "兵庫県北部"];
		string[] advisory = ["北海道太平洋沿岸西部", "北海道日本海沿岸北部", "北海道日本海沿岸南部", "青森県日本海沿岸", "秋田県", "京都府", "鳥取県", "島根県出雲・石見", "隠岐", "山口県日本海沿岸", "福岡県日本海沿岸", "佐賀県北部", "壱岐・対馬"];
		string[] downgradedWarning = [.. warning, "石川県能登"];
		string[] allAdvisory = [.. downgradedWarning, .. advisory];
		var at0230 = allAdvisory.Except(["福岡県日本海沿岸", "佐賀県北部"]).ToArray();
		var at0730 = at0230.Except(["隠岐", "山口県日本海沿岸"]).ToArray();
		return new(new Uri("https://www.jma.go.jp/jma/kishou/books/saigaiji/saigaiji_2024/saigaiji_202403.pdf"),
			new DateTime(2024, 1, 1, 16, 10, 22), "石川県能登地方", 7.6f,
			[
				Snapshot(new(2024, 1, 1, 16, 12, 0), "津波警報・注意報発表", [], firstWarning, firstAdvisory),
				Snapshot(new(2024, 1, 1, 16, 22, 0), "大津波警報・津波警報・注意報発表", ["石川県能登"], warning, advisory),
				Snapshot(new(2024, 1, 1, 20, 30, 0), "大津波警報から津波警報へ切り替え", [], downgradedWarning, advisory),
				Snapshot(new(2024, 1, 2, 1, 15, 0), "津波警報から津波注意報へ切り替え", [], [], allAdvisory),
				Snapshot(new(2024, 1, 2, 2, 30, 0), "津波注意報を一部解除", [], [], at0230),
				Snapshot(new(2024, 1, 2, 7, 30, 0), "津波注意報を一部解除", [], [], at0730),
				new(new(2024, 1, 2, 10, 0, 0), "全ての津波注意報解除", null, null, null, null, null, AllAreasCleared: true),
			], [], [], JmaTsunamiArchiveService.CurrentParserVersion);
	}

	private static HistoricalTsunamiUpdate Snapshot(DateTime time, string summary, string[] major, string[] warning, string[] advisory)
		=> new(time, summary, major, warning, advisory, [], null, IsFullSnapshot: true);
}
