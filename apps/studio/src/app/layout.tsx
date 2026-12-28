import type { Metadata } from 'next';
import { WebAnalytics } from '@/components/WebAnalytics';
import { ProductAnalytics } from '@/components/ProductAnalytics';
import './globals.css';

export const metadata: Metadata = {
  title: 'Modeller Studio',
  description: 'Local definition design tool for Modeller.',
};

// Vercel serves the analytics script only on the hosted playground. In local Studio it is a 404.
const isPlayground = process.env.NEXT_PUBLIC_MODELLER_STUDIO_MODE === 'playground';

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="en" suppressHydrationWarning>
      <body>
        {children}
        {isPlayground ? <WebAnalytics /> : null}
        <ProductAnalytics />
      </body>
    </html>
  );
}
