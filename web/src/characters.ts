/**
 * SF6 角色识别辅助：与 Core/Slots/SlotsCharacterMap.cs 保持同一份 esfNNN → 角色名映射。
 * 角色展示/筛选优先按文件路径中的 esfNNN 推断（Slotsloader 语义），无法识别时再回退 modinfo.category。
 */
export const SF6_CHARACTERS: ReadonlyArray<{ code: string; name: string }> = [
  { code: 'esf001', name: 'Ryu' },
  { code: 'esf002', name: 'Luke' },
  { code: 'esf003', name: 'Kimberly' },
  { code: 'esf004', name: 'Chun-Li' },
  { code: 'esf005', name: 'Manon' },
  { code: 'esf006', name: 'Zangief' },
  { code: 'esf007', name: 'JP' },
  { code: 'esf008', name: 'Dhalsim' },
  { code: 'esf009', name: 'Cammy' },
  { code: 'esf010', name: 'Ken' },
  { code: 'esf011', name: 'Dee Jay' },
  { code: 'esf012', name: 'Lily' },
  { code: 'esf013', name: 'A.K.I' },
  { code: 'esf014', name: 'Rashid' },
  { code: 'esf015', name: 'Blanka' },
  { code: 'esf016', name: 'Juri' },
  { code: 'esf017', name: 'Marisa' },
  { code: 'esf018', name: 'Guile' },
  { code: 'esf019', name: 'Ed' },
  { code: 'esf020', name: 'E. Honda' },
  { code: 'esf021', name: 'Jamie' },
  { code: 'esf022', name: 'Akuma' },
  { code: 'esf025', name: 'Sagat' },
  { code: 'esf026', name: 'M. Bison' },
  { code: 'esf027', name: 'Terry' },
  { code: 'esf028', name: 'Mai' },
  { code: 'esf029', name: 'Elena' },
  { code: 'esf030', name: 'C. Viper' },
  { code: 'esf031', name: 'Alex' },
  { code: 'esf032', name: 'Ingrid' },
  { code: 'esf033', name: 'Yasmine' },
  { code: 'esf034', name: 'Arjun' },
]

const CHARACTERS_BY_CODE = new Map(SF6_CHARACTERS.map((item) => [item.code, item.name]))
const ESF_PATH_PATTERN = /(?:^|[^A-Za-z0-9])esf(\d{3})(?![0-9])/gi

/** 从 mod 文件路径中提取可识别的 SF6 角色名（按 esf 编号排序、去重）。 */
export function charactersFromPaths(paths: Iterable<string>): string[] {
  const codes = new Set<number>()
  for (const path of paths) {
    ESF_PATH_PATTERN.lastIndex = 0
    let match: RegExpExecArray | null
    while ((match = ESF_PATH_PATTERN.exec(path.replace(/\\/g, '/'))) !== null) {
      const code = Number(match[1])
      if (code > 0) {
        codes.add(code)
      }
    }
  }

  const result: string[] = []
  for (const code of [...codes].sort((a, b) => a - b)) {
    const name = CHARACTERS_BY_CODE.get(`esf${String(code).padStart(3, '0')}`)
    if (name && !result.includes(name)) {
      result.push(name)
    }
  }
  return result
}
