import {
  Box,
  Code2,
  Container,
  Cpu,
  Database,
  FileCode2,
  GitBranch,
  Hexagon,
  Package,
  Terminal,
  Wrench,
} from 'lucide-react';

interface ToolIconProps {
  readonly toolId: string;
  readonly className?: string;
}

export function ToolIcon({toolId, className = 'w-4 h-4'}: ToolIconProps) {
  const id = toolId.toLowerCase();

  let Icon = Wrench;
  let containerTone = 'bg-slate-100 text-slate-700 border-slate-200/80';

  if (id.includes('node') || id === 'npm' || id === 'pnpm' || id === 'yarn') {
    Icon = Hexagon;
    containerTone = 'bg-emerald-50 text-emerald-700 border-emerald-200/70';
  } else if (id.includes('dotnet') || id.includes('nuget') || id.includes('msbuild')) {
    Icon = Cpu;
    containerTone = 'bg-indigo-50 text-indigo-700 border-indigo-200/70';
  } else if (id.includes('git') && !id.includes('github')) {
    Icon = GitBranch;
    containerTone = 'bg-orange-50 text-orange-700 border-orange-200/70';
  } else if (id.includes('python') || id.includes('pip')) {
    Icon = FileCode2;
    containerTone = 'bg-sky-50 text-sky-700 border-sky-200/70';
  } else if (id.includes('docker')) {
    Icon = Container;
    containerTone = 'bg-cyan-50 text-cyan-700 border-cyan-200/70';
  } else if (id.includes('vscode') || id.includes('code')) {
    Icon = Code2;
    containerTone = 'bg-blue-50 text-blue-700 border-blue-200/70';
  } else if (id.includes('winget') || id.includes('chocolatey') || id.includes('scoop')) {
    Icon = Package;
    containerTone = 'bg-teal-50 text-teal-700 border-teal-200/70';
  } else if (id.includes('sql') || id.includes('postgres')) {
    Icon = Database;
    containerTone = 'bg-slate-100 text-slate-700 border-slate-200/80';
  } else if (id.includes('powershell') || id.includes('terminal') || id.includes('shell')) {
    Icon = Terminal;
    containerTone = 'bg-slate-100 text-slate-800 border-slate-200/80';
  } else if (id.includes('sdk') || id.includes('jdk') || id.includes('rust') || id.includes('go')) {
    Icon = Box;
    containerTone = 'bg-amber-50 text-amber-700 border-amber-200/70';
  }

  return (
    <span
      className={`inline-flex items-center justify-center w-8 h-8 rounded-md border shrink-0 ${containerTone}`}
      aria-hidden="true"
    >
      <Icon className={className} />
    </span>
  );
}
