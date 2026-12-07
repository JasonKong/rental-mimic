import { jsonLdText } from '@/lib/structuredData';

/** Structured data for search engines. Browsers do not run this type of script. */
export function JsonLd({ data }: { data: unknown }) {
  return (
    <script
      type="application/ld+json"
      // The text is JSON with every "<" escaped, so it cannot close the element.
      dangerouslySetInnerHTML={{ __html: jsonLdText(data) }}
    />
  );
}
