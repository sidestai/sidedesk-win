#!/usr/bin/env python3
# 把含 CJK+符号的合并字体换血到某个 WINE 前缀的 drive_c/windows/Fonts/（#692）
#
# 为什么必须成对换：dwrite 只认 HKLM ...\Fonts 注册表里登记的**路径**，而路径可能指向两处——
# 前缀自有副本（C:\windows\Fonts\*.ttf）与外部登记（Z:\home\...）。只换其中一份，另一份会把它顶掉，
# 表现为「族能解析却缺字形」（FontCoverageE2ETests.可解析的字体族应覆盖界面字形 红）。
#
# 为什么是 Python：要改 TTF 的 name 表把内部族名改写成目标族（Segoe UI / Tahoma / …），
# 否则合并体的族名会与原字体冲突，dwrite 解析反而更乱。PowerShell 做不了 name 表重写，故用 fontTools。
#
# 用法：
#   python3 tools/tests/wine-cjk-fonts.py --merged <合并字体.ttf> <WINE前缀> [...]
#   python3 tools/tests/wine-cjk-fonts.py --merged M.ttf --plan-only      # 只打印计划不写盘
# 合并字体要求：含 U+4E2D 等 CJK 与 ▾▼▶✕⋯✓ 图标字形的单文件（可由多字体 merge 得到）。
import argparse
import os
import sys

# 前缀内文件名 -> (家族名, PostScript 名)。跟 FontCoverageE2ETests.ThemeFontFamilies() 的取值面对齐。
PLAN = {
    'arial.ttf':    ('Arial', 'Arial'),
    'segoeui.ttf':  ('Segoe UI', 'SegoeUI'),
    'segoeuib.ttf': ('Segoe UI', 'SegoeUI-Bold'),
    'tahoma.ttf':   ('Tahoma', 'Tahoma'),
    'seguiemj.ttf': ('Segoe UI Emoji', 'SegoeUIEmoji'),
    'msyhui.ttf':   ('Microsoft YaHei UI', 'MicrosoftYaHeiUI'),
    'msyh.ttf':     ('Microsoft YaHei', 'MicrosoftYaHei'),
    'simsun.ttf':   ('SimSun', 'SimSun'),
    'simhei.ttf':   ('SimHei', 'SimHei'),
}


def swap(merged, dst, fam, ps):
    from fontTools.ttLib import TTFont
    f = TTFont(merged)
    for rec in f['name'].names:
        if rec.nameID in (1, 4, 16):
            rec.string = fam
        elif rec.nameID == 6:
            rec.string = ps
        elif rec.nameID == 17:
            rec.string = 'Regular'
    tmp = dst + '.new'
    f.save(tmp)
    os.replace(tmp, dst)


def main():
    ap = argparse.ArgumentParser(description='WINE 前缀字体换血（#692）')
    ap.add_argument('prefixes', nargs='*', help='WINE 前缀目录，例 ~/.wine-ci-2')
    ap.add_argument('--merged', required=True, help='含 CJK+符号的合并字体文件')
    ap.add_argument('--plan-only', action='store_true', help='只打印计划，不写盘')
    a = ap.parse_args()

    if not os.path.exists(a.merged):
        sys.exit(f'合并体不存在: {a.merged}')
    if not a.prefixes:
        sys.exit('至少给一个 WINE 前缀目录')

    for p in a.prefixes:
        fonts = os.path.join(os.path.expanduser(p), 'drive_c', 'windows', 'Fonts')
        if not os.path.isdir(fonts):
            print(f'跳过（无 Fonts 目录）: {fonts}')
            continue
        for fn, (fam, ps) in PLAN.items():
            dst = os.path.join(fonts, fn)
            if not os.path.exists(dst):
                continue  # 前缀里本来没有这份就不管
            if a.plan_only:
                print(f'plan {dst}  <- {a.merged}  as {fam} / {ps}')
                continue
            try:
                swap(a.merged, dst, fam, ps)
                from fontTools.ttLib import TTFont
                cmap = TTFont(dst, lazy=True).getBestCmap() or {}
                print(f'ok   {dst}  cjk={0x4E2D in cmap}')
            except Exception as e:
                print(f'FAIL {dst}: {e}')


if __name__ == '__main__':
    main()
