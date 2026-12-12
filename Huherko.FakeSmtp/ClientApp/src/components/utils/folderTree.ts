// Drzewo folderów użytkownika po lewej stronie listy wiadomości (ADR-067). Czysta logika bez zależności od Vue,
// żeby dało się ją testować przez `node --test`.

export interface FolderLike {
    id: string;
    parentId: string | null;
    name: string;
    path: string;
    kind: string;
    isSystem: boolean;
}

export interface FolderTreeNode {
    id: string;
    label: string;
    /** Ścieżka folderu; jest też kluczem węzła i wartością parametru folderName listy wiadomości. */
    path: string;
    kind: string;
    isSystem: boolean;
    children: FolderTreeNode[];
}

/**
 * Buduje drzewo z płaskiej listy (kolejność rodzeństwa jak na wejściu). Folder, którego rodzica nie ma na liście
 * (np. po usunięciu), trafia na najwyższy poziom, żeby nigdy nie zniknął z widoku.
 */
export function buildFolderTree(folders: FolderLike[]): FolderTreeNode[] {
    const nodes = new Map<string, FolderTreeNode>();
    for (const f of folders) {
        nodes.set(f.id, { id: f.id, label: f.name, path: f.path, kind: f.kind, isSystem: f.isSystem, children: [] });
    }

    const roots: FolderTreeNode[] = [];
    for (const f of folders) {
        const node = nodes.get(f.id)!;
        const parent = f.parentId ? nodes.get(f.parentId) : undefined;
        (parent && parent !== node ? parent.children : roots).push(node);
    }

    return roots;
}

/** Ścieżki wszystkich węzłów mających dzieci (do początkowego rozwinięcia drzewa). */
export function expandablePaths(tree: FolderTreeNode[]): string[] {
    const result: string[] = [];
    const walk = (nodes: FolderTreeNode[]) => {
        for (const n of nodes) {
            if (n.children.length > 0) {
                result.push(n.path);
                walk(n.children);
            }
        }
    };
    walk(tree);
    return result;
}

/** Identyfikatory przeciąganych wiadomości: całe zaznaczenie, gdy przeciągany wiersz do niego należy, inaczej tylko ten wiersz. */
export function dragIds(draggedId: string, checkedIds: string[]): string[] {
    return checkedIds.includes(draggedId) ? [...checkedIds] : [draggedId];
}
