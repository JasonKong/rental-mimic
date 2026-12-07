// @vitest-environment node
import { describe, expect, it } from 'vitest';
import type { PublicProduct } from '@/api/model';
import { jsonLdText, productJsonLd } from './structuredData';

const site = new URL('https://hire.example.nz');
const mini: PublicProduct = {
  slug: 'mini-excavator',
  name: 'Mini excavator',
  description: 'A small excavator for tight sites.',
  category: { slug: 'excavators', name: 'Excavators' },
  topCategory: { slug: 'earthmoving', name: 'Earthmoving' },
  specs: [{ name: 'Operating weight', value: '1.7 t' }],
  images: [{ url: '/api/public/images/a.png', width: 480, height: 360, altText: 'The front.' }],
};

describe('product structured data', () => {
  it('describes the product with absolute addresses and no price', () => {
    expect(productJsonLd(mini, site)).toEqual({
      '@context': 'https://schema.org',
      '@type': 'Product',
      name: 'Mini excavator',
      description: 'A small excavator for tight sites.',
      url: 'https://hire.example.nz/equipment/excavators/mini-excavator',
      image: ['https://hire.example.nz/api/public/images/a.png'],
      category: 'Earthmoving > Excavators',
      additionalProperty: [{ '@type': 'PropertyValue', name: 'Operating weight', value: '1.7 t' }],
    });
  });

  it('leaves out what a product does not have', () => {
    const data = productJsonLd({ ...mini, description: '', specs: [], images: [] }, site);

    expect(Object.keys(data)).toEqual(['@context', '@type', 'name', 'url', 'category']);
  });

  it('cannot be closed early by text in the data', () => {
    const text = jsonLdText({ name: 'Bucket </script><script>alert(1)</script>' });

    expect(text).not.toContain('<');
    expect(JSON.parse(text)).toEqual({ name: 'Bucket </script><script>alert(1)</script>' });
  });
});
