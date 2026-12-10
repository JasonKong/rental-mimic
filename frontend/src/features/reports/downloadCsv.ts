/**
 * Asks the API for a report as CSV and hands the file to the browser. A plain link cannot send
 * `Accept: text/csv`, so the file is fetched and saved from a blob.
 */
export async function downloadCsv(
  path: string,
  params: Record<string, string | number | undefined>,
): Promise<void> {
  const url = new URL(path, window.location.href);
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined) {
      url.searchParams.set(key, String(value));
    }
  }

  const response = await fetch(url, {
    headers: { Accept: 'text/csv' },
    credentials: 'same-origin',
  });
  if (!response.ok) {
    throw new Error(`The report could not be downloaded (status ${response.status}).`);
  }

  const name = /filename="?([^";]+)"?/.exec(response.headers.get('Content-Disposition') ?? '')?.[1];
  const link = document.createElement('a');
  const blobUrl = URL.createObjectURL(await response.blob());
  link.href = blobUrl;
  link.download = name ?? 'report.csv';
  document.body.append(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(blobUrl);
}
