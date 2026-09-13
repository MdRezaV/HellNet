/// <reference types="vite/client" />

declare module 'react-syntax-highlighter' {
  import { ReactNode } from 'react';
  export interface SyntaxHighlighterProps {
    language?: string;
    style?: Record<string, unknown>;
    customStyle?: Record<string, unknown>;
    codeTagProps?: Record<string, unknown>;
    useInlineStyles?: boolean;
    showLineNumbers?: boolean;
    showInlineLineNumbers?: boolean;
    startingLineNumber?: number;
    lineNumberContainerStyle?: Record<string, unknown>;
    lineNumberStyle?: Record<string, unknown> | ((lineNumber: number) => Record<string, unknown>);
    wrapLines?: boolean;
    wrapLongLines?: boolean;
    lineRenderer?: (props: Record<string, unknown>) => ReactNode;
    renderer?: (props: Record<string, unknown>) => ReactNode;
    PreTag?: React.ElementType | ((props: Record<string, unknown>) => ReactNode);
    CodeTag?: React.ElementType | ((props: Record<string, unknown>) => ReactNode);
    children: string | string[] | string[][];
    [key: string]: unknown;
  }
  export const Prism: React.FC<SyntaxHighlighterProps>;
  export const Light: React.FC<SyntaxHighlighterProps>;
  const SyntaxHighlighter: React.FC<SyntaxHighlighterProps>;
  export default SyntaxHighlighter;
}

declare module 'react-syntax-highlighter/dist/esm/languages/prism/*' {
  const language: any;
  export default language;
}

declare module 'react-syntax-highlighter/dist/esm/styles/prism/*' {
  const style: Record<string, unknown>;
  export default style;
}

interface ElectronAPI {
  openFolder(): Promise<string | null>
  getInitialWorkspace(): Promise<string | null>
  onOpenWorkspacePath(callback: (dir: string) => void): void
  clipboard: {
    writeText(text: string): Promise<void>
    readText(): Promise<string>
  }
}

interface Window {
  electronAPI: ElectronAPI
  showDirectoryPicker(options?: { mode?: 'read' | 'readwrite' }): Promise<FileSystemDirectoryHandle>
}
