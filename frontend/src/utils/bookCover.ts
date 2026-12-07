/** Resolve the supplied FF-numbered cover beside a book's existing art assets. */
export function bookCoverPath(title: string, assetReference?: string | null): string | null {
  const code = title.match(/^FF\d{2}/i)?.[0]?.toUpperCase();
  if (!code || !assetReference?.startsWith('/assets/game-art/')) return null;

  const folder = assetReference.replace(/\/[^/]+$/, '');
  const extension = code === 'FF27' ? 'png' : 'jpg';
  return `${folder}/${code}.${extension}`;
}
