using System;
using System.Collections.Generic;

namespace BiliDesk.Views.TV;

internal enum TvPlayerLayer { Hidden, Controls, Menu }
internal enum TvKey { Left, Right, Up, Down, Confirm, Back }
internal enum TvPlayerAction { SeekBack, SeekForward, VolumeUp, VolumeDown, ShowControls, Move, Invoke, CloseMenu, HideControls, Exit }

internal static class TvNavigation
{
    internal const long FooterWrapDelayMs = 450;

    internal static bool SuppressPlaybackBack(long now, long? hiddenAt) =>
        hiddenAt.HasValue && now - hiddenAt.Value is >= 0 and < 1000;

    internal static bool CanWrapFromFooter(bool repeat, long now, long allowedAt) => !repeat && now >= allowedAt;

    internal static TvPlayerAction PlayerAction(TvPlayerLayer layer, TvKey key, bool progressFocused = false, bool live = false) =>
        (layer, key, progressFocused && !live) switch
    {
        (TvPlayerLayer.Hidden, TvKey.Left or TvKey.Right, _) when live => TvPlayerAction.ShowControls,
        (TvPlayerLayer.Hidden, TvKey.Left, _) or (TvPlayerLayer.Controls, TvKey.Left, true) => TvPlayerAction.SeekBack,
        (TvPlayerLayer.Hidden, TvKey.Right, _) or (TvPlayerLayer.Controls, TvKey.Right, true) => TvPlayerAction.SeekForward,
        (TvPlayerLayer.Hidden, TvKey.Up, _) => TvPlayerAction.VolumeUp,
        (TvPlayerLayer.Hidden, TvKey.Down, _) => TvPlayerAction.VolumeDown,
        (TvPlayerLayer.Hidden, TvKey.Confirm, _) => TvPlayerAction.ShowControls,
        (TvPlayerLayer.Hidden, TvKey.Back, _) => TvPlayerAction.Exit,
        (TvPlayerLayer.Controls, TvKey.Back, _) => TvPlayerAction.HideControls,
        (TvPlayerLayer.Menu, TvKey.Back, _) => TvPlayerAction.CloseMenu,
        (_, TvKey.Confirm, _) => TvPlayerAction.Invoke,
        _ => TvPlayerAction.Move
    };

    internal static int RestoreIndex(IReadOnlyList<string> ids, string id, int position)
    {
        if (ids.Count == 0) return -1;
        position = Math.Clamp(position, 0, ids.Count - 1);
        if (ids[position] == id) return position;
        for (int i = 0; i < ids.Count; i++)
            if (ids[i] == id) return i;
        return position;
    }
}
