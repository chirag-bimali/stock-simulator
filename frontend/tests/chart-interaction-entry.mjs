import { createElement } from 'react'
import { createRoot } from 'react-dom/client'
import { MarketChart } from '../src/features/investor/market/chart/MarketChart.tsx'

window.mountChart = () => createRoot(document.querySelector('main')).render(
  createElement(MarketChart, { stockId: 2, symbol: 'TEST', currencySymbol: 'Rs' }))
