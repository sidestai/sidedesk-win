using System;
using System.Collections.Generic;
using System.Linq;

namespace SideDesk.Models;

/// <summary>
/// 「手工序」与「派生序」的共存规则（#845 行项拖拽调序）。
///
/// <para><b>为什么需要这层</b>：便签/记事/剪贴板收藏的显示顺序是<b>派生</b>的（更新时间倒序），
/// 待办是「未完成在前」—— 只改列表顺序不会生效，重绘就被派生规则洗回去。因此这几类模型带
/// <c>SortIndex</c>（1..n，0 = 从未手工排过），显示序由本类统一裁定：<b>任一项被拖过 = 手工序接管</b>，
/// 否则维持原派生序（存量用户零变化）。</para>
///
/// <para><b>未标号项（SortIndex=0）落哪一头由 <c>unsetGoesFirst</c> 决定，且必须与该卡的既有口径一致</b>：
/// 便签/记事/剪贴板收藏的新项本来就显示在最前（新增走 <c>Insert(0)</c> + 时间倒序），故落头；
/// 待办的新项本来就落在未完成组末尾（新增走 <c>Add</c> + 稳定排序），故落尾。
/// <see cref="Apply{T}(IEnumerable{T}, Func{T, int}, bool, Func<IEnumerable{T}, IEnumerable{T}})"/>
/// 用的是 <see cref="Enumerable.OrderBy{TSource, TKey}(IEnumerable{TSource}, Func{TSource, TKey})"/>（稳定），
/// 同为未标号的项保持原相对序。</para>
///
/// <para><b>顺带解决跨端保序</b>：<c>SortIndex</c> 是行 content 的一部分，改序即改 content →
/// 云同步的按行 diff 会把它推上去（与 <c>QuickItem.SortIndex</c> 同机制），无需改服务端。</para>
/// </summary>
public static class ManualOrder
{
    /// <summary>「从未手工排过」的哨兵值（模型字段默认值，旧数据反序列化后也是它）。</summary>
    public const int Unset = 0;

    /// <summary>手工序是否已接管：任一项带非 0 序号即算。</summary>
    public static bool IsActive<T>(IEnumerable<T> src, Func<T, int> indexOf) => src.Any(x => indexOf(x) != Unset);

    /// <summary>
    /// 裁定显示序：手工序未接管 → 按 <paramref name="derived"/>（既有派生规则）；
    /// 已接管 → 按 <c>SortIndex</c> 升序，未标号项按 <paramref name="unsetGoesFirst"/> 落头或落尾。
    /// </summary>
    public static List<T> Apply<T>(IEnumerable<T> src, Func<T, int> indexOf, bool unsetGoesFirst,
                                   Func<IEnumerable<T>, IEnumerable<T>> derived)
    {
        var list = src as IList<T> ?? src.ToList();
        if (!IsActive(list, indexOf)) return derived(list).ToList();
        return list.OrderBy(x => Key(indexOf(x), unsetGoesFirst)).ToList();
    }

    /// <summary>
    /// 同 <see cref="Apply{T}(IEnumerable{T}, Func{T, int}, bool, Func<IEnumerable{T}, IEnumerable{T}})"/>，
    /// 但 <paramref name="primaryKey"/> 恒为主键（如待办的「未完成在前」）：手工序只在同主键分组内生效，
    /// 于是拖拽不会把已完成项拖到未完成区，勾选完成仍照常沉底。
    /// </summary>
    public static List<T> Apply<T, TKey>(IEnumerable<T> src, Func<T, int> indexOf, bool unsetGoesFirst,
                                         Func<IEnumerable<T>, IEnumerable<T>> derived, Func<T, TKey> primaryKey)
    {
        var list = src as IList<T> ?? src.ToList();
        if (!IsActive(list, indexOf)) return derived(list).ToList();
        return list.OrderBy(primaryKey).ThenBy(x => Key(indexOf(x), unsetGoesFirst)).ToList();
    }

    /// <summary>拖拽落位后按显示顺序重排 1..n（写回模型；<see cref="Unset"/> 不再出现，手工序自此接管）。</summary>
    public static void Reindex<T>(IEnumerable<T> ordered, Action<T, int> setIndex)
    {
        var i = 1;
        foreach (var x in ordered) setIndex(x, i++);
    }

    private static int Key(int index, bool unsetGoesFirst) =>
        index == Unset ? (unsetGoesFirst ? int.MinValue : int.MaxValue) : index;
}
