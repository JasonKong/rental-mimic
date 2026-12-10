/**
 * A bar drawn with plain CSS, `percent` of the width of its track (0 to 100). The caller works
 * the percentage out from the API's own figures; the label is the text a screen reader gets.
 */
export function ReportBar({ percent, label }: { percent: number; label: string }) {
  const width = Math.min(100, Math.max(0, percent));
  return (
    <div
      role="img"
      aria-label={label}
      style={{ background: '#f0f0f0', borderRadius: 3, height: 10, minWidth: 80 }}
    >
      <div style={{ background: '#1677ff', borderRadius: 3, height: 10, width: `${width}%` }} />
    </div>
  );
}
