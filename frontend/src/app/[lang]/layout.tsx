import {Locale, i18n} from '@/i18n/config'
import { LegacyAuthCleanup } from '@/stores/userAuthStore'
import { ThemeProvider } from '@/components/providers/theme-provider'
import type {Metadata} from 'next'
import '@fontsource-variable/plus-jakarta-sans'
import '@fontsource/almarai/300.css'
import '@fontsource/almarai/400.css'
import '@fontsource/almarai/700.css'
import '@fontsource/almarai/800.css'
import '../globals.css'

export const metadata: Metadata = {
  title: '',
  description:'',
}

interface Props {
  children: React.ReactNode
  params: Promise<{lang: string}>
}

export default async function RootLayout({children, params}: Readonly<Props>) {
  const {lang} = await params
  const locale: Locale = i18n.locales.includes(lang as Locale)
    ? lang as Locale
    : i18n.defaultLocale
  const isArabic = locale === 'ar'
  const direction = i18n.langDirection[locale]
  const fontClassName = isArabic ? 'font-arabic' : 'font-latin'

  return (
    <html lang={locale} dir={direction} suppressHydrationWarning>
      <body className={fontClassName}>
        <LegacyAuthCleanup />
        <ThemeProvider attribute='class' defaultTheme='system' enableSystem disableTransitionOnChange>
          {children}
        </ThemeProvider>
      </body>
    </html>
  )
}
