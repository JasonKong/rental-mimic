import type {
  AssetResponse,
  AssetSummary,
  BranchResponse,
  BranchSummary,
  CategoryTreeNode,
  ClosureResponse,
  CustomerResponse,
  CustomerSummary,
  MeResponse,
  PriceListResponse,
  PriceListSummary,
  ProductResponse,
  ProductSummary,
  RegionResponse,
  WeekHours,
} from '../api/model';

export const north: RegionResponse = {
  id: 1,
  code: 'NTH',
  name: 'North',
  currency: 'NZD',
  taxRate: 0.15,
  branchCount: 2,
};

export const australia: RegionResponse = {
  id: 4,
  code: 'AUS',
  name: 'Australia',
  currency: 'AUD',
  taxRate: 0.1,
  branchCount: 1,
};

export const auckland: BranchResponse = {
  id: 10,
  code: 'AKL01',
  name: 'Auckland',
  slug: 'auckland',
  regionId: 1,
  regionCode: 'NTH',
  regionName: 'North',
  currency: 'NZD',
  timeZoneId: 'Pacific/Auckland',
  addressLine: '1 Example Road',
  city: 'Auckland',
  postcode: '1010',
  phone: '09 000 0000',
  isActive: true,
  remindersEnabled: true,
  version: 'AAAAAAAAB9E=',
};

export const admin: MeResponse = {
  id: 1,
  email: 'admin@example.test',
  displayName: 'Avery Admin',
  role: 'Admin',
  homeBranchId: null,
  regionId: null,
};

export const northManager: MeResponse = {
  id: 2,
  email: 'north.manager@example.test',
  displayName: 'Noa North',
  role: 'RegionManager',
  homeBranchId: null,
  regionId: north.id,
};

export const aucklandStaff: MeResponse = {
  id: 3,
  email: 'akl.staff@example.test',
  displayName: 'Sam Staff',
  role: 'Staff',
  homeBranchId: auckland.id,
  regionId: null,
};

export const australiaManager: MeResponse = {
  id: 4,
  email: 'aus.manager@example.test',
  displayName: 'Ari Australia',
  role: 'RegionManager',
  homeBranchId: null,
  regionId: australia.id,
};

export const hamilton: BranchSummary = {
  id: 11,
  code: 'HLZ01',
  name: 'Hamilton',
  regionId: north.id,
  regionName: 'North',
  city: 'Hamilton',
  timeZoneId: 'Pacific/Auckland',
  isActive: false,
};

export function summaryOf(branch: BranchResponse): BranchSummary {
  const { id, code, name, regionId, regionName, city, timeZoneId, isActive } = branch;
  return { id, code, name, regionId, regionName, city, timeZoneId, isActive };
}

/** Weekdays 07:30 to 17:00 and Saturday morning; closed on Sunday. */
export const standardWeek: WeekHours = {
  days: [
    ...(['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday'] as const).map((dayOfWeek) => ({
      dayOfWeek,
      opensAt: '07:30:00',
      closesAt: '17:00:00',
    })),
    { dayOfWeek: 'Saturday', opensAt: '08:00:00', closesAt: '12:00:00' },
  ],
};

export const anniversaryDay: ClosureResponse = {
  id: 100,
  branchId: auckland.id,
  date: '2027-01-25',
  reason: 'Anniversary Day',
};

/** Earthmoving (Excavators, Loaders) and Lifting (Scissor lifts, empty). */
export const categoryTree: CategoryTreeNode[] = [
  {
    id: 20,
    name: 'Earthmoving',
    slug: 'earthmoving',
    sortOrder: 0,
    productCount: 3,
    children: [
      {
        id: 21,
        parentId: 20,
        name: 'Excavators',
        slug: 'excavators',
        sortOrder: 0,
        productCount: 2,
      },
      { id: 22, parentId: 20, name: 'Loaders', slug: 'loaders', sortOrder: 1, productCount: 1 },
    ],
  },
  {
    id: 30,
    name: 'Lifting',
    slug: 'lifting',
    sortOrder: 1,
    productCount: 0,
    children: [
      {
        id: 31,
        parentId: 30,
        name: 'Scissor lifts',
        slug: 'scissor-lifts',
        sortOrder: 0,
        productCount: 0,
      },
    ],
  },
];

export const miniExcavator: ProductResponse = {
  id: 50,
  sku: 'EXC-17',
  name: 'Mini excavator',
  slug: 'mini-excavator',
  description: 'A small excavator for tight sites.',
  categoryId: 21,
  categoryName: 'Excavators',
  parentCategoryId: 20,
  parentCategoryName: 'Earthmoving',
  specs: [{ name: 'Operating weight', value: '1.7 t' }],
  turnaroundMinutes: 90,
  serviceIntervalDays: null,
  serviceMinutes: 1440,
  isActive: true,
  version: 'AAAAAAAAC9E=',
  images: [],
};

export const compactLoader: ProductSummary = {
  id: 51,
  sku: 'LDR-1',
  name: 'Compact loader',
  categoryId: 22,
  categoryName: 'Loaders',
  isActive: false,
  unitCount: 4,
};

export function productSummaryOf(product: ProductResponse, unitCount = 3): ProductSummary {
  const { id, sku, name, categoryId, categoryName, isActive } = product;
  return { id, sku, name, categoryId, categoryName, isActive, unitCount };
}

/** A mini excavator at Auckland, in service. */
export const aucklandExcavator: AssetResponse = {
  id: 70,
  assetTag: 'EXC-0001',
  productId: miniExcavator.id,
  productSku: miniExcavator.sku,
  productName: miniExcavator.name,
  branchId: auckland.id,
  branchCode: auckland.code,
  branchName: auckland.name,
  regionId: north.id,
  timeZoneId: 'Pacific/Auckland',
  serialNumber: 'ME17-2026-001',
  status: 'InService',
  acquiredOn: '2026-06-01',
  version: 'AAAAAAAAD9E=',
};

export function assetSummaryOf(asset: AssetResponse): AssetSummary {
  const {
    id,
    assetTag,
    productId,
    productSku,
    productName,
    branchId,
    branchCode,
    serialNumber,
    status,
  } = asset;
  return {
    id,
    assetTag,
    productId,
    productSku,
    productName,
    branchId,
    branchCode,
    serialNumber,
    status,
  };
}

/** An account customer with a discount. */
export const harbourBuilders: CustomerResponse = {
  id: 42,
  code: 'CUS-00042',
  name: 'Harbour Builders Ltd',
  type: 'Account',
  discountPercent: 12.5,
  email: 'accounts@harbour-builders.example',
  phone: null,
  isActive: true,
  version: 'AAAAAAAAE9E=',
  onlineLogin: null,
};

/** A walk-in customer, inactive. */
export const anaLee: CustomerSummary = {
  id: 43,
  code: 'CUS-00043',
  name: 'Ana Lee',
  type: 'WalkIn',
  discountPercent: 0,
  email: null,
  phone: '021 555 0111',
  isActive: false,
};

export function customerSummaryOf(customer: CustomerResponse): CustomerSummary {
  const { id, code, name, type, discountPercent, email, phone, isActive } = customer;
  return { id, code, name, type, discountPercent, email, phone, isActive };
}

/** North's own list: a priced product, an inactive priced one, and one it does not price. */
export const north2026: PriceListResponse = {
  id: 3,
  name: 'North 2026',
  regionId: north.id,
  regionName: north.name,
  customerId: null,
  customerName: null,
  currency: 'NZD',
  validFrom: '2026-01-01',
  version: 'AAAAAAAAF9E=',
  rows: [
    {
      productId: 50,
      sku: 'EXC-17',
      productName: 'Mini excavator',
      categoryName: 'Excavators',
      productIsActive: true,
      rates: {
        halfDayRate: null,
        dayRate: '168.00',
        weekRate: '672.00',
        monthRate: '2016.00',
        weekendRate: '336.00',
        longTermRate: '1680.00',
        minimumCharge: '0.00',
      },
    },
    {
      productId: 51,
      sku: 'LDR-1',
      productName: 'Compact loader',
      categoryName: 'Loaders',
      productIsActive: false,
      rates: {
        halfDayRate: '95.00',
        dayRate: '158.00',
        weekRate: '632.00',
        monthRate: '1896.00',
        weekendRate: null,
        longTermRate: null,
        minimumCharge: '0.00',
      },
    },
    {
      productId: 52,
      sku: 'PMS-5',
      productName: 'Submersible pump',
      categoryName: 'Pumps',
      productIsActive: true,
      rates: null,
    },
  ],
};

export const default2026: PriceListSummary = {
  id: 1,
  name: 'Default 2026',
  regionId: null,
  regionName: null,
  customerId: null,
  customerName: null,
  currency: 'NZD',
  validFrom: '2026-01-01',
  rateCount: 60,
};

/** Harbour Builders' own list, for a dozen products. */
export const harbour2026: PriceListSummary = {
  id: 9,
  name: 'Harbour 2026',
  regionId: null,
  regionName: null,
  customerId: harbourBuilders.id,
  customerName: harbourBuilders.name,
  currency: 'NZD',
  validFrom: '2026-01-01',
  rateCount: 12,
};

export function priceListSummaryOf(list: PriceListResponse): PriceListSummary {
  const { id, name, regionId, regionName, customerId, customerName, currency, validFrom } = list;
  return {
    id,
    name,
    regionId,
    regionName,
    customerId,
    customerName,
    currency,
    validFrom,
    rateCount: list.rows.filter((row) => row.rates !== null).length,
  };
}
