import Image from 'next/image';
import Link from 'next/link';
import type { PublicProductSummary } from '@/api/model';
import { productHref } from '@/lib/catalogue';
import { FromPrice } from './catalogue/FromPrices';

/** A product in a list: its main picture, its name as the link, and the start of its description. */
export function ProductCard({ product }: { product: PublicProductSummary }) {
  return (
    <article className="flex h-full flex-col rounded border border-brand-100">
      {product.image ? (
        <Image
          unoptimized
          src={product.image.url}
          alt={product.image.altText}
          width={product.image.width}
          height={product.image.height}
          className="aspect-[4/3] w-full rounded-t object-cover"
        />
      ) : (
        <div className="flex aspect-[4/3] items-center justify-center rounded-t bg-brand-50 text-sm text-brand-700">
          No picture yet
        </div>
      )}
      <div className="flex flex-1 flex-col p-4">
        <h3 className="text-lg font-semibold">
          <Link
            href={productHref(product)}
            className="text-brand-700 underline hover:text-brand-600"
          >
            {product.name}
          </Link>
        </h3>
        <p className="mt-1 text-sm text-brand-700">{product.category.name}</p>
        <FromPrice slug={product.slug} />
        {product.description && <p className="mt-2 line-clamp-3 text-sm">{product.description}</p>}
      </div>
    </article>
  );
}
