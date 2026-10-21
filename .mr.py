import io, json
dev = io.open('/tmp/reg_dev.json', encoding='utf-8-sig').read()
t670 = json.load(open('/tmp/reg_670.json', encoding='utf-8-sig'))
seam = next(x for x in t670['services'] if x['name'] == 'ServiceSeam')
block = json.dumps(seam, ensure_ascii=False, indent=2)
lines = block.split(chr(10))
indented = chr(10).join('  ' + l for l in lines)
full = '    {' + chr(10) + indented + chr(10) + '    },'
marker = chr(10) + '  ],'
si = dev.index('"services"')
idx = dev.index(marker, si)
dev2 = dev[:idx] + ',' + chr(10) + full + dev[idx:]
io.open('docs/registry.json', 'w', encoding='utf-8').write(dev2)
json.loads(dev2)
print('merged, JSON ok')