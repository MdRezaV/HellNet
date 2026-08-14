export function normalizeLineEndings(text: string): string {
  if (text.indexOf('\r') === -1) return text
  return text.replace(/\r\n?/g, '\n')
}