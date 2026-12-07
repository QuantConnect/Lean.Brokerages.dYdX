/*
 * QUANTCONNECT.COM - Democratizing Finance, Empowering Individuals.
 * Lean Algorithmic Trading Engine v2.0. Copyright 2014 QuantConnect Corporation.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using NUnit.Framework;
using QuantConnect.Interfaces;
using QuantConnect.Securities;
using System.Collections.Generic;
using Moq;
using QuantConnect.Configuration;
using QuantConnect.Data;
using QuantConnect.Data.Market;
using QuantConnect.Orders;
using QuantConnect.Orders.TimeInForces;
using QuantConnect.Packets;
using QuantConnect.Tests.Brokerages;
using QuantConnect.Tests.Common.Securities;

namespace QuantConnect.Brokerages.dYdX.Tests
{
    [TestFixture]
    [Explicit("Requires manual execution on MAINNET due to reliance on real-time market volatility for order fills.")]
    public partial class dYdXBrokerageTests : BrokerageTests
    {
        private static readonly Symbol _ethusd = Symbol.Create("ETHUSD", SecurityType.CryptoFuture, Market.DYDX);
        private static readonly Symbol _linkusd = Symbol.Create("LINKUSD", SecurityType.CryptoFuture, Market.DYDX);

        protected override Symbol Symbol => _ethusd;
        protected override SecurityType SecurityType => SecurityType.CryptoFuture;

        protected override decimal GetDefaultQuantity() => 0.001m;

        protected override IBrokerage CreateBrokerage(IOrderProvider orderProvider, ISecurityProvider securityProvider)
        {
            var privateKey = Config.Get("dydx-private-key-hex");
            var address = Config.Get("dydx-address");
            var subaccountNumber = checked((uint)Config.GetInt("dydx-subaccount-number"));
            var nodeUrlGrpc = Config.Get("dydx-node-api-grpc", "https://test-dydx-grpc.kingnodes.com:443");
            var indexerUrlRest = Config.Get("dydx-indexer-api-rest", "https://indexer.v4testnet.dydx.exchange/v4");
            var indexerUrlWss = Config.Get("dydx-indexer-api-wss", "wss://indexer.v4testnet.dydx.exchange/v4/ws");
            var chainId = Config.Get("dydx-chain-id", "dydx-testnet-4");

            var securities = new SecurityManager(new TimeKeeper(DateTime.UtcNow, TimeZones.NewYork))
            {
                { Symbol, CreateSecurity(Symbol) }
            };
            var algorithmSettings = new AlgorithmSettings();
            var transactions = new SecurityTransactionManager(null, securities);
            transactions.SetOrderProcessor(new FakeOrderProcessor());

            var algorithm = new Mock<IAlgorithm>();
            algorithm.Setup(a => a.Transactions).Returns(transactions);
            algorithm.Setup(a => a.Securities).Returns(securities);
            algorithm.Setup(a => a.BrokerageModel).Returns(new dYdXBrokerageModel());
            algorithm.Setup(a => a.Portfolio)
                .Returns(new SecurityPortfolioManager(securities, transactions, algorithmSettings));

            return new dYdXBrokerage(
                privateKey,
                address,
                chainId,
                subaccountNumber,
                nodeUrlGrpc,
                indexerUrlRest,
                indexerUrlWss,
                algorithm.Object,
                orderProvider,
                new LiveNodePacket());
        }

        protected override bool IsAsync() => true;


        protected override bool IsCancelAsync()
        {
            // Although dYdX cancellation is asynchronous, we return false here because
            // BrokerageTests.CancelOrders cannot properly handle the early return
            // in the Brokerage.CancelOrder method.
            return false;
        }

        protected override decimal GetAskPrice(Symbol symbol)
        {
            throw new NotImplementedException();
        }

        /// <summary>
        /// Provides the data required to test each order type in various cases
        /// </summary>
        private static IEnumerable<TestCaseData> OrderParameters()
        {
            yield return new TestCaseData(new MarketOrderTestParameters(_ethusd));
            yield return new TestCaseData(new NonUpdateableLimitOrderTestParameters(_ethusd, 10000m, 0.01m));
            yield return new TestCaseData(new NonUpdateableStopMarketOrderTestParameters(_ethusd, 10000m, 0.01m));
            yield return new TestCaseData(new NonUpdateableStopLimitOrderTestParameters(_ethusd, 10000m, 0.01m));
        }

        [Test, TestCaseSource(nameof(OrderParameters))]
        public override void CancelOrders(OrderTestParameters parameters)
        {
            base.CancelOrders(parameters);
        }

        [Test, TestCaseSource(nameof(OrderParameters))]
        public override void LongFromZero(OrderTestParameters parameters)
        {
            base.LongFromZero(parameters);
        }

        [Test, TestCaseSource(nameof(OrderParameters))]
        public override void CloseFromLong(OrderTestParameters parameters)
        {
            base.CloseFromLong(parameters);
        }

        [Test, TestCaseSource(nameof(OrderParameters))]
        public override void ShortFromZero(OrderTestParameters parameters)
        {
            base.ShortFromZero(parameters);
        }

        [Test, TestCaseSource(nameof(OrderParameters))]
        public override void CloseFromShort(OrderTestParameters parameters)
        {
            base.CloseFromShort(parameters);
        }

        [Test, TestCaseSource(nameof(OrderParameters))]
        public override void ShortFromLong(OrderTestParameters parameters)
        {
            base.ShortFromLong(parameters);
        }

        [Test, TestCaseSource(nameof(OrderParameters))]
        public override void LongFromShort(OrderTestParameters parameters)
        {
            base.LongFromShort(parameters);
        }

        [Test]
        public void GetOpenOrdersWhenLimitOrderIsDay()
        {
            var endOfDay = IgnoreNearEndOfUtcDay();

            var parameters = new NonUpdateableLimitOrderTestParameters(_linkusd, 1000m, 1m, new dYdXOrderProperties { TimeInForce = TimeInForce.Day });
            var order = PlaceOrderWaitForStatus(parameters.CreateLongOrder(1m), OrderStatus.Submitted);
            var brokerId = order.BrokerId.Single();

            // the indexer REST API can lag behind the WebSocket update that reported the order as submitted
            Order openOrder = null;
            var stopwatch = Stopwatch.StartNew();
            while (openOrder == null && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
            {
                openOrder = Brokerage.GetOpenOrders().SingleOrDefault(o => o.BrokerId.Contains(brokerId));
                if (openOrder == null)
                {
                    Thread.Sleep(TimeSpan.FromSeconds(1));
                }
            }

            Assert.IsNotNull(openOrder, $"Order {brokerId} wasn't listed in the open orders");
            var timeInForce = openOrder.TimeInForce as GoodTilDateTimeInForce;
            Assert.IsNotNull(timeInForce);
            Assert.AreEqual(endOfDay, timeInForce.Expiry);
        }

        private static IEnumerable<TestCaseData> DayOrderParameters()
        {
            var properties = new dYdXOrderProperties { TimeInForce = TimeInForce.Day };
            yield return new TestCaseData(new NonUpdateableLimitOrderTestParameters(_linkusd, 1000m, 1m, properties));
            yield return new TestCaseData(new NonUpdateableStopLimitOrderTestParameters(_linkusd, 1000m, 1m, properties));
        }

        [Test, TestCaseSource(nameof(DayOrderParameters))]
        public void CancelOrderWhenOrderIsDay(OrderTestParameters parameters)
        {
            // an order expiring at the end of the day would also be reported as canceled
            IgnoreNearEndOfUtcDay();

            var order = PlaceOrderWaitForStatus(parameters.CreateLongOrder(1m), OrderStatus.Submitted);

            using var canceled = new ManualResetEventSlim(false);
            EventHandler<List<OrderEvent>> onOrdersStatusChanged = (_, orderEvents) =>
            {
                if (orderEvents.Any(e => e.OrderId == order.Id && e.Status == OrderStatus.Canceled))
                {
                    canceled.Set();
                }
            };
            Brokerage.OrdersStatusChanged += onOrdersStatusChanged;
            try
            {
                Assert.IsTrue(Brokerage.CancelOrder(order));
                Assert.IsTrue(canceled.Wait(TimeSpan.FromSeconds(20)), $"Order {order.Id} wasn't canceled");
            }
            finally
            {
                Brokerage.OrdersStatusChanged -= onOrdersStatusChanged;
            }
        }

        /// <summary>
        /// Ignores the test in the last minute of the UTC day, when a day order would expire during it
        /// </summary>
        /// <returns>The end of the current UTC day</returns>
        private static DateTime IgnoreNearEndOfUtcDay()
        {
            var utcNow = DateTime.UtcNow;
            var endOfDay = Expiry.EndOfDay(utcNow);
            if (endOfDay - utcNow < TimeSpan.FromMinutes(1))
            {
                Assert.Ignore("Too close to midnight UTC: the day order would expire during the test");
            }
            return endOfDay;
        }

        public static Security CreateSecurity(Symbol symbol)
        {
            var timezone = TimeZones.NewYork;

            var config = new SubscriptionDataConfig(
                typeof(TradeBar),
                symbol,
                Resolution.Hour,
                timezone,
                timezone,
                true,
                false,
                false);

            return new Security(
                SecurityExchangeHours.AlwaysOpen(timezone),
                config,
                new Cash(Currencies.USD, 0, 1),
                SymbolProperties.GetDefault(Currencies.USD),
                ErrorCurrencyConverter.Instance,
                RegisteredSecurityDataTypesProvider.Null,
                new SecurityCache()
            );
        }
    }
}