export function normalizeLineEndings(text: string): string {
  if (text.indexOf('\r') === -1) return text
  return text.replace(/\r\n?/g, '\n')
}

export interface RawBlock {
  blockType: number
  data: string
  orderIndex: number
  verifyState?: number
  verifyMessage?: string | null
}

export function buildRawTextFromBlocks(blocks: RawBlock[]): string {
  const sorted = [...blocks].sort((a, b) => a.orderIndex - b.orderIndex)
  const parts: string[] = []

  for (const block of sorted) {
    let parsed: Record<string, unknown>
    try {
      parsed = JSON.parse(block.data)
    } catch {
      continue
    }

    switch (block.blockType) {
      case 0: // Text
        if (typeof parsed.text === 'string' && parsed.text) {
          parts.push(parsed.text)
        }
        break
      case 1: { // FileDelete
        const isBinary = !!parsed.isBinary
        parts.push(`@@DELETE ${parsed.path ?? ''}${isBinary ? ' (binary)' : ''}`)
        break
      }
      case 2: // FileReplace
        parts.push(
          `@@EDIT ${parsed.path ?? ''}\n@@SEARCH\n${parsed.search ?? ''}\n@@REPLACE\n${parsed.replace ?? ''}\n@@END`
        )
        break
      case 3: // FileCreate
        parts.push(`@@FILE ${parsed.path ?? ''}\n${parsed.content ?? ''}\n@@END`)
        break
      case 5: // Commit
        parts.push(`@@COMMIT ${parsed.message ?? ''}`)
        break
      case 6: // FileMove
        parts.push(`@@MOVE ${parsed.oldPath ?? ''} -> ${parsed.newPath ?? ''}`)
        break
      case 7: // FileCopy
        parts.push(`@@COPY ${parsed.sourcePath ?? ''} -> ${parsed.destPath ?? ''}`)
        break
      case 8: // Grep
        parts.push(`@@GREP ${parsed.path ?? ''}\n${parsed.pattern ?? ''}\n@@END`)
        break
      case 10: // Include
        parts.push(`@@INCLUDE ${parsed.path ?? ''}`)
        break
      case 11: { // Task
        const files = Array.isArray(parsed.files) ? (parsed.files as string[]).join(', ') : ''
        parts.push(
          `@@TASK ${parsed.number ?? ''}\nFiles: ${files}\nDescription: ${parsed.description ?? ''}\n@@END`
        )
        break
      }
      case 12: // FeatureRequest
        parts.push(`@@FEATURE ${parsed.feature ?? ''}`)
        break
      case 13: { // Review
        const files = Array.isArray(parsed.files) ? (parsed.files as string[]).join(', ') : ''
        parts.push(
          `@@REVIEW ${parsed.number ?? ''}\nFiles: ${files}\nCriteria: ${parsed.criteria ?? ''}\n@@END`
        )
        break
      }
      default:
        break
    }
  }

  return parts.join('\n\n')
}