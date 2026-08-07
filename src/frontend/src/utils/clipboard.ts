export async function clipboardWriteText(text: string): Promise<void> {
  if (window.electronAPI?.clipboard) {
    await window.electronAPI.clipboard.writeText(text)
    return
  }
  if (navigator.clipboard?.writeText) {
    await navigator.clipboard.writeText(text)
    return
  }
  const textarea = document.createElement('textarea')
  textarea.value = text
  textarea.style.position = 'fixed'
  textarea.style.opacity = '0'
  document.body.appendChild(textarea)
  textarea.select()
  document.execCommand('copy')
  document.body.removeChild(textarea)
}

export async function clipboardReadText(): Promise<string> {
  if (window.electronAPI?.clipboard) {
    return await window.electronAPI.clipboard.readText()
  }
  if (navigator.clipboard?.readText) {
    return await navigator.clipboard.readText()
  }
  return ''
}