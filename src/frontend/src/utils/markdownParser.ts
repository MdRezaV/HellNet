export interface RawBlock {
  blockType: number
  data: string
  orderIndex: number
  verifyState?: number
  verifyMessage?: string | null
}

function toolCall(name: string, input: Record<string, unknown>): string {
  return `<tool_call>\n${JSON.stringify({ name, input }, null, 2)}\n</tool_call>`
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
      case 1: // FileDelete
        parts.push(toolCall('file_delete', { path: parsed.path ?? '' }))
        break
      case 2: // FileReplace
        parts.push(
          toolCall('file_edit', {
            path: parsed.path ?? '',
            search: parsed.search ?? '',
            replace: parsed.replace ?? '',
          })
        )
        break
      case 3: // FileCreate
        parts.push(toolCall('file_create', { path: parsed.path ?? '', content: parsed.content ?? '' }))
        break
      case 4: // ShellCommand
        parts.push(toolCall('shell_command', { number: parsed.number ?? '', command: parsed.command ?? '' }))
        break
      case 5: // Commit
        parts.push(toolCall('commit', { message: parsed.message ?? '' }))
        break
      case 6: // FileMove
        parts.push(toolCall('file_move', { oldPath: parsed.oldPath ?? '', newPath: parsed.newPath ?? '' }))
        break
      case 7: // FileCopy
        parts.push(
          toolCall('file_copy', { sourcePath: parsed.sourcePath ?? '', destPath: parsed.destPath ?? '' })
        )
        break
      case 10: // Include
        parts.push(toolCall('file_include', { path: parsed.path ?? '' }))
        break
      case 11: // Task
        parts.push(
          toolCall('task', {
            number: parsed.number ?? '',
            files: Array.isArray(parsed.files) ? parsed.files : [],
            description: parsed.description ?? '',
          })
        )
        break
      case 12: // FeatureRequest
        parts.push(toolCall('feature_request', { feature: parsed.feature ?? '' }))
        break
      case 13: // Review
        parts.push(
          toolCall('review', {
            number: parsed.number ?? '',
            files: Array.isArray(parsed.files) ? parsed.files : [],
            description: parsed.description ?? '',
          })
        )
        break
      default:
        break
    }
  }

  return parts.join('\n\n')
}
