import { createElement } from 'react'
import { createRoot } from 'react-dom/client'
import { MarketChart } from '../src/features/investor/market/chart/MarketChart.tsx'

let root
window.mountChart = (props = {}) => {
  root ??= createRoot(document.querySelector('main'))
  root.render(createElement(MarketChart, { stockId: 2, symbol: 'TEST', currencySymbol: 'Rs', ...props }))
}
