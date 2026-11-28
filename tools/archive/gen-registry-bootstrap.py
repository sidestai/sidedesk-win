# -*- coding: utf-8 -*-
"""一次性自举脚本：从代码事实生成 docs/registry.json 初始基线（[FLY-3]）。
非 CI 组成部分——仅首次建表用，此后注册表由人手工维护 + check-registry.ps1 门禁校验。"""
import re, json, collections, glob, os

BS = chr(92)
def norm(p): return p.replace(BS, '/')
def read(p): return open(p, encoding='utf-8-sig').read()

NL = chr(10)

# ---- settings：Settings.cs 公有自动属性 + 前置 /// 摘要 ----
settings = []
pending = ""
for ln in read('src/SideDesk/Settings.cs').split(NL):
    st = ln.strip()
    if st.startswith('///'):
        pending += st.replace('///', '').replace('<summary>', '').replace('</summary>', '').strip() + ' '
        continue
    m = re.match(r'public\s+[\w<>?\[\],\. ]+?\s+(\w+)\s*\{\s*get;', st)
    if m:
        settings.append({"name": m.group(1), "file": "src/SideDesk/Settings.cs",
                         "summary": pending.strip()[:120], "docRef": ""})
    if st and not st.startswith('//'):
        pending = ""

# ---- services：Services/ 公有类 + 类级 /// 摘要 ----
services = []
for path in sorted(glob.glob('src/SideDesk/Services/**/*.cs', recursive=True)):
    if '/obj/' in norm(path):
        continue
    txt = read(path)
    for m in re.finditer(r'((?:\s*///[^\n]*\n)*)\s*public\s+(?:static\s+|sealed\s+|abstract\s+){0,2}(?:partial\s+)?class\s+(\w+)', txt):
        doc = re.sub(r'\s*///|<summary>|</summary>', ' ', m.group(1))
        doc = re.sub(r'\s+', ' ', doc).strip()
        services.append({"name": m.group(2), "file": norm(path), "summary": doc[:120], "docRef": ""})

# ---- logCategories：代码中实际使用的 RuntimeLog 分类 ----
cats = set()
pat_bracket = re.compile(r'RuntimeLog\.(?:Debug|Info|Warn|Error)\("\[([A-Za-z0-9_]+)\]')
pat_twoarg = re.compile(r'RuntimeLog\.(?:Debug|Info|Warn|Error)\("([A-Za-z0-9_]+)",')
for path in glob.glob('src/SideDesk/**/*.cs', recursive=True) + glob.glob('plugins/*/*.cs'):
    if '/obj/' in norm(path):
        continue
    txt = read(path)
    for m in pat_bracket.finditer(txt):
        cats.add(m.group(1))
    for m in pat_twoarg.finditer(txt):
        cats.add(m.group(1))

registry = collections.OrderedDict()
registry["_readme"] = ("代码对象注册表：AI 感知入口 + CI 一致性基线（tools/check-registry.ps1 双向孤儿检测）。"
                       "格式与注册流程见 docs/registry.md。只登记身份与指针，不登记状态（体量/版本等必腐数据不入表）。")
registry["settings"] = sorted(settings, key=lambda x: x["name"])
registry["services"] = sorted(services, key=lambda x: x["name"])
registry["logCategories"] = sorted(cats)
registry["resources"] = collections.OrderedDict([
    ("domains", [
        {"name": "api.sidedesk.bigjing.com", "purpose": "中文区后端 API（ApiRegion=zh，默认）", "source": "src/SideDesk/Constants.cs"},
        {"name": "api.sidedesk.desktxp.com", "purpose": "国际区后端 API（ApiRegion=en）", "source": "src/SideDesk/Constants.cs"},
        {"name": "cdn.bigjing.com/updates/sidedesk-cn", "purpose": "中文区 Velopack 更新源（生产 feed）", "source": "src/SideDesk/Constants.cs"},
        {"name": "sidedesk.bigjing.com / sidedesk.desktxp.com", "purpose": "产品主页（分区域）", "source": "src/SideDesk/Constants.cs"},
        {"name": "support.qq.com/products/801966", "purpose": "功能建议社区（设置-关于，仅中文显示）", "source": "SettingsWindow.xaml.cs"},
    ]),
    ("secrets", [
        {"name": "VPK_SIGN_PARAMS", "purpose": "生产发布签名参数（vpk --signParams）",
         "status": "未配置（缺省时出未签名包并警告）"},
    ]),
    ("environments", [
        {"name": "staging", "purpose": "内测通道：tag v*-beta* → 不签名 prerelease",
         "status": "GitHub Environments 待管理员创建（release.yml environment: 行为注释态）"},
        {"name": "production", "purpose": "生产通道：tag v* → 签名正式 Release",
         "status": "Environments 待建；CDN 上传凭证未接入（产物手工发布到更新源）"},
    ]),
])

os.makedirs('docs', exist_ok=True)
with open('docs/registry.json', 'w', encoding='utf-8', newline=chr(10)) as f:
    f.write(json.dumps(registry, ensure_ascii=False, indent=2) + NL)
print(f"settings={len(settings)} services={len(services)} logCategories={len(cats)}")
