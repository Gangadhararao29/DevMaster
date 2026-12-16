import {lstat, readdir, readFile, realpath, stat} from 'node:fs/promises';
import type {IFileSystem} from '../../DevDoctor.Core/index.ts';

export class NodeFileSystem implements IFileSystem {
  async exists(targetPath: string): Promise<boolean> {
    try {
      await stat(targetPath);
      return true;
    } catch {
      return false;
    }
  }

  async isFile(targetPath: string): Promise<boolean> {
    try {
      const info = await stat(targetPath);
      return info.isFile();
    } catch {
      return false;
    }
  }

  async isDirectory(targetPath: string): Promise<boolean> {
    try {
      const info = await stat(targetPath);
      return info.isDirectory();
    } catch {
      return false;
    }
  }

  async isSymbolicLink(targetPath: string): Promise<boolean> {
    try {
      const info = await lstat(targetPath);
      return info.isSymbolicLink();
    } catch {
      return false;
    }
  }

  async realPath(targetPath: string): Promise<string | null> {
    try {
      return await realpath(targetPath);
    } catch {
      return null;
    }
  }

  async readDirectory(dirPath: string): Promise<readonly string[]> {
    try {
      return await readdir(dirPath);
    } catch {
      return [];
    }
  }

  async getFileSize(filePath: string): Promise<number | null> {
    try {
      const info = await stat(filePath);
      return info.isFile() ? info.size : null;
    } catch {
      return null;
    }
  }

  async readTextFile(filePath: string): Promise<string | null> {
    try {
      return await readFile(filePath, 'utf8');
    } catch {
      return null;
    }
  }
}
