/** Printing an invoice or a credit note leaves out the menus and the page's controls. */
export const printStyles = `
@media print {
  .ant-layout-sider, .ant-layout-header, .invoice-actions { display: none !important; }
  .ant-layout-content, .ant-card { padding: 0 !important; margin: 0 !important; border: 0 !important; box-shadow: none !important; }
}`;
