// Created: 2026-12-11
// Purpose: Coordinate in-conversation text search, ActivityGroup expansion,
//          exclusive highlight tracking, and wrap-around navigation.

using System.Collections.ObjectModel;
using PIHarness.App.ViewModels;
using PIHarness.Core.Models;

namespace PIHarness.App.Presentation;

public sealed class ConversationFindCoordinator
{
    private readonly List<ChatItemViewModel> _matches = [];
    private readonly ReadOnlyCollection<ChatItemViewModel> _readOnlyMatches;
    private readonly Dictionary<ChatItemViewModel, ChatItemViewModel> _owners = new();
    private ChatItemViewModel? _highlightedItem;
    private int _currentIndex = -1;
    private bool _hasQuery;

    public ConversationFindCoordinator()
    {
        _readOnlyMatches = _matches.AsReadOnly();
    }

    public IReadOnlyList<ChatItemViewModel> Matches => _readOnlyMatches;

    public int CurrentIndex => _currentIndex;

    public ChatItemViewModel? CurrentMatch =>
        _currentIndex >= 0 && _currentIndex < _matches.Count ? _matches[_currentIndex] : null;

    public string CountText
    {
        get
        {
            if (!_hasQuery)
            {
                return string.Empty;
            }

            return _matches.Count == 0
                ? "无结果"
                : $"{_currentIndex + 1}/{_matches.Count}";
        }
    }

    public void Search(IEnumerable<ChatItemViewModel> items, string? query)
    {
        ArgumentNullException.ThrowIfNull(items);

        ClearCore();

        var trimmed = query?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return;
        }

        _hasQuery = true;
        CollectMatches(items, trimmed, owner: null);

        if (_matches.Count > 0)
        {
            _currentIndex = 0;
            ApplyCurrentHighlight();
        }
    }

    public ChatItemViewModel? Move(int delta)
    {
        if (_matches.Count == 0)
        {
            return null;
        }

        var count = _matches.Count;
        var baseIndex = _currentIndex < 0 ? 0 : _currentIndex;
        _currentIndex = ((baseIndex + delta) % count + count) % count;
        ApplyCurrentHighlight();
        return CurrentMatch;
    }

    public void Clear()
    {
        ClearCore();
    }

    private void ClearCore()
    {
        if (_highlightedItem is not null)
        {
            _highlightedItem.IsHighlighted = false;
            _highlightedItem = null;
        }

        foreach (var match in _matches)
        {
            match.IsHighlighted = false;
        }

        _matches.Clear();
        _owners.Clear();
        _currentIndex = -1;
        _hasQuery = false;
    }

    private void CollectMatches(
        IEnumerable<ChatItemViewModel> items,
        string query,
        ChatItemViewModel? owner)
    {
        foreach (var item in items)
        {
            if (item.Kind == ChatItemKind.ActivityGroup)
            {
                CollectMatches(item.Children, query, item);
                continue;
            }

            if (!IsSearchableKind(item.Kind))
            {
                continue;
            }

            if (!item.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            _matches.Add(item);
            if (owner is not null)
            {
                _owners[item] = owner;
                owner.IsExpanded = true;
            }
        }
    }

    private void ApplyCurrentHighlight()
    {
        if (_highlightedItem is not null)
        {
            _highlightedItem.IsHighlighted = false;
            _highlightedItem = null;
        }

        var match = CurrentMatch;
        if (match is null)
        {
            return;
        }

        if (_owners.TryGetValue(match, out var owner))
        {
            owner.IsExpanded = true;
        }

        if (match.Kind is ChatItemKind.Thinking or ChatItemKind.Tool)
        {
            match.IsExpanded = true;
        }

        match.IsHighlighted = true;
        _highlightedItem = match;
    }

    private static bool IsSearchableKind(ChatItemKind kind) =>
        kind is ChatItemKind.User
            or ChatItemKind.Assistant
            or ChatItemKind.System
            or ChatItemKind.Error
            or ChatItemKind.Queued
            or ChatItemKind.Tool
            or ChatItemKind.Thinking;
}
